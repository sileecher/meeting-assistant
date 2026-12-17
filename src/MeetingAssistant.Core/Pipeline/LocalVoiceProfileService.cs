using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

/// <summary>
/// Opt-in, on-device local voice profile enrollment and conservative suggestion service.
/// Disabled by default; never activates microphone, never stores reference audio copies,
/// never sends profile data to external providers or exports, and never presents uncalibrated
/// cosine similarity as a percentage.
/// </summary>
public sealed class LocalVoiceProfileService
{
    public const float DefaultMinSimilarity = 0.65f;
    public const float DefaultMinTopTwoMargin = 0.10f;
    public const float DefaultMinIntraClusterConsistency = 0.55f;
    private const int MaxEvaluatedSegments = 5;

    private readonly AppSettings _settings;
    private readonly IMeetingRepository _repository;
    private readonly IVoiceEmbeddingExtractor _extractor;
    private readonly IVoiceProfileProtector _protector;

    public LocalVoiceProfileService(
        AppSettings settings,
        IMeetingRepository repository,
        IVoiceEmbeddingExtractor extractor,
        IVoiceProfileProtector protector)
    {
        _settings = settings;
        _repository = repository;
        _extractor = extractor;
        _protector = protector;
    }

    public bool IsEnabled => _settings.EnableLocalVoiceProfiles;
    public bool IsSupported => _extractor.IsSupported;

    public async Task<VoiceProfileRecord> EnrollProfileAsync(
        string displayName,
        bool participantConsent,
        IReadOnlyList<VoiceSampleSlice> candidateSlices,
        CancellationToken ct = default)
    {
        if (!_settings.EnableLocalVoiceProfiles)
            throw new InvalidOperationException(AppText.Get("VoiceProfile.Disabled"));
        if (!participantConsent)
            throw new InvalidOperationException("Participant consent is required before creating a local voice profile.");
        if (!_extractor.IsSupported)
            throw new InvalidOperationException(AppText.Get("VoiceProfile.ModelNotReady"));
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 120)
            throw new ArgumentException(AppText.Get("Local.SpeakerName"), nameof(displayName));

        var cleanSlices = new List<VoiceSampleSlice>();
        long totalCleanMs = 0;
        foreach (var slice in candidateSlices)
        {
            if (VoiceProfileSampleValidator.IsCleanEligibleSegment(slice.Segment, slice.Mono16kSamples, out _))
            {
                cleanSlices.Add(slice);
                totalCleanMs += (slice.Segment.EndMs - slice.Segment.StartMs);
            }
        }

        if (cleanSlices.Count == 0 || totalCleanMs < VoiceProfileSampleValidator.MinTotalCleanDurationMs)
            throw new InvalidDataException("Enrollment requires clean, single-speaker speech samples totaling at least 2.5 seconds.");

        var embeddings = new List<float[]>();
        foreach (var slice in cleanSlices.Take(MaxEvaluatedSegments))
        {
            ct.ThrowIfCancellationRequested();
            var emb = await _extractor.ExtractEmbeddingAsync(slice.Mono16kSamples, ct).ConfigureAwait(false);
            if (emb is { Length: > 0 } && emb.All(float.IsFinite))
                embeddings.Add(NormalizeVector(emb));
        }

        if (embeddings.Count == 0)
            throw new InvalidDataException("Could not extract a valid local voice representation from the selected audio.");

        // Reject inconsistent multi-speaker enrollment samples
        if (embeddings.Count >= 2 && ComputeAveragePairwiseCosine(embeddings) < DefaultMinIntraClusterConsistency)
            throw new InvalidDataException("Selected enrollment samples appear to contain inconsistent or mixed voices.");

        var profile = new VoiceProfileRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = displayName.Trim(),
            ModelVersion = _extractor.ModelVersion,
            IsEnabled = true,
            SampleCount = embeddings.Count,
            Embeddings = embeddings,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        await SaveEncryptedProfileAsync(profile, ct).ConfigureAwait(false);
        return profile;
    }

    public async Task<VoiceProfileMatchOutcome> SuggestMatchForSpeakerAsync(
        SpeakerRecord speaker,
        IReadOnlyList<VoiceSampleSlice> speakerSlices,
        CancellationToken ct = default)
    {
        if (!_settings.EnableLocalVoiceProfiles)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.Disabled, Reason: "feature_disabled");

        if (!string.IsNullOrWhiteSpace(speaker.VerifiedDisplayName))
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.AlreadyVerified, Reason: "user_verified_preserved");

        if (!_extractor.IsSupported)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.ModelUnavailable, Reason: "embedding_model_not_ready");

        var cleanSlices = speakerSlices
            .Where(s => VoiceProfileSampleValidator.IsCleanEligibleSegment(s.Segment, s.Mono16kSamples, out _))
            .OrderByDescending(s => s.Segment.EndMs - s.Segment.StartMs)
            .Take(MaxEvaluatedSegments)
            .ToList();

        long totalMs = cleanSlices.Sum(s => s.Segment.EndMs - s.Segment.StartMs);
        if (cleanSlices.Count == 0 || totalMs < VoiceProfileSampleValidator.MinTotalCleanDurationMs)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.InsufficientCleanSamples, EvaluatedSegmentCount: cleanSlices.Count, Reason: "insufficient_clean_speech");

        var profiles = (await ListProfilesAsync(ct).ConfigureAwait(false))
            .Where(p => p.IsEnabled &&
                        string.Equals(p.ModelVersion, _extractor.ModelVersion, StringComparison.Ordinal) &&
                        p.Embeddings.Count > 0)
            .ToList();
        if (profiles.Count == 0)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.NoMatch, EvaluatedSegmentCount: cleanSlices.Count, Reason: "no_active_profiles");

        var queryEmbeddings = new List<float[]>();
        foreach (var slice in cleanSlices)
        {
            ct.ThrowIfCancellationRequested();
            var emb = await _extractor.ExtractEmbeddingAsync(slice.Mono16kSamples, ct).ConfigureAwait(false);
            if (emb is { Length: > 0 } && emb.All(float.IsFinite))
                queryEmbeddings.Add(NormalizeVector(emb));
        }

        if (queryEmbeddings.Count == 0)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.InsufficientCleanSamples, Reason: "no_valid_embeddings");

        // Multi-sample intra-cluster consistency guard (rejects mixed/noisy/different-channel clusters)
        if (queryEmbeddings.Count >= 2 && ComputeAveragePairwiseCosine(queryEmbeddings) < DefaultMinIntraClusterConsistency)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.InconsistentSpeakerCluster, EvaluatedSegmentCount: queryEmbeddings.Count, Reason: "inconsistent_cluster_samples");

        // Score every active profile by mean cosine similarity across evaluated clean segments
        var scored = new List<(VoiceProfileRecord Profile, float MeanScore, int SegmentWins)>();
        var perSegmentWinners = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var q in queryEmbeddings)
        {
            string? segBestId = null;
            float segBestScore = float.NegativeInfinity;
            foreach (var p in profiles)
            {
                float sim = ComputeProfileSimilarity(q, p.Embeddings);
                if (sim > segBestScore)
                {
                    segBestScore = sim;
                    segBestId = p.Id;
                }
            }
            if (segBestId is not null && segBestScore >= DefaultMinSimilarity)
                perSegmentWinners[segBestId] = perSegmentWinners.TryGetValue(segBestId, out int w) ? w + 1 : 1;
        }

        foreach (var p in profiles)
        {
            float mean = queryEmbeddings.Average(q => ComputeProfileSimilarity(q, p.Embeddings));
            perSegmentWinners.TryGetValue(p.Id, out int wins);
            scored.Add((p, mean, wins));
        }

        var ranked = scored.OrderByDescending(x => x.MeanScore).ToList();
        var top = ranked[0];
        if (top.MeanScore < DefaultMinSimilarity)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.NoMatch, EvaluatedSegmentCount: queryEmbeddings.Count, Reason: "below_threshold");

        // Require clear top-2 margin when two or more profiles exist
        if (ranked.Count >= 2 && (top.MeanScore - ranked[1].MeanScore) < DefaultMinTopTwoMargin)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.AmbiguousCandidates, EvaluatedSegmentCount: queryEmbeddings.Count, Reason: "top_two_too_close");

        // Require majority of evaluated segments to agree on the winning profile
        double agreementRatio = (double)top.SegmentWins / queryEmbeddings.Count;
        if (agreementRatio < 0.60)
            return new VoiceProfileMatchOutcome(VoiceProfileMatchStatus.InconsistentSpeakerCluster, EvaluatedSegmentCount: queryEmbeddings.Count, Reason: "low_segment_agreement");

        // Record as suggestion ONLY (never overwrites user-verified identity!)
        await _repository.SetSpeakerProfileSuggestionAsync(speaker.MeetingId, speaker.Id, top.Profile.Id, top.Profile.DisplayName, ct).ConfigureAwait(false);
        return new VoiceProfileMatchOutcome(
            VoiceProfileMatchStatus.PossibleMatch,
            MatchedProfileId: top.Profile.Id,
            MatchedProfileName: top.Profile.DisplayName,
            EvaluatedSegmentCount: queryEmbeddings.Count,
            Reason: "possible_match");
    }

    public async Task<IReadOnlyList<VoiceProfileRecord>> ListProfilesAsync(CancellationToken ct = default)
    {
        var rows = await _repository.ListVoiceProfilesAsync(ct).ConfigureAwait(false);
        var list = new List<VoiceProfileRecord>(rows.Count);
        foreach (var row in rows)
        {
            try
            {
                var plain = _protector.Unprotect(row.EncryptedPayload);
                try
                {
                    var profile = JsonSerializer.Deserialize<VoiceProfileRecord>(plain);
                    if (profile is not null)
                    {
                        profile.Id = row.Id;
                        profile.IsEnabled = row.IsEnabled;
                        profile.ModelVersion = row.ModelVersion;
                        profile.SampleCount = row.SampleCount;
                        list.Add(profile);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch
            {
                // Ignore corrupt or different-user encrypted profile rows safely.
            }
        }
        return list;
    }

    public Task SetProfileEnabledAsync(string profileId, bool enabled, CancellationToken ct = default) =>
        _repository.SetVoiceProfileEnabledAsync(profileId, enabled, ct);

    public Task DeleteProfileAsync(string profileId, CancellationToken ct = default) =>
        _repository.DeleteVoiceProfileAsync(profileId, ct);

    public Task AcceptSuggestionAsync(string meetingId, string speakerId, string profileId, string profileName, CancellationToken ct = default) =>
        _repository.AcceptSpeakerProfileSuggestionAsync(meetingId, speakerId, profileId, profileName, ct);

    public Task RejectSuggestionAsync(string meetingId, string speakerId, CancellationToken ct = default) =>
        _repository.RejectSpeakerProfileSuggestionAsync(meetingId, speakerId, ct);

    private async Task SaveEncryptedProfileAsync(VoiceProfileRecord profile, CancellationToken ct)
    {
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(profile));
        byte[] encrypted;
        try
        {
            encrypted = _protector.Protect(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        await _repository.UpsertVoiceProfileAsync(new StoredVoiceProfileRow
        {
            Id = profile.Id,
            EncryptedPayload = encrypted,
            ModelVersion = profile.ModelVersion,
            IsEnabled = profile.IsEnabled,
            SampleCount = profile.SampleCount,
            CreatedAt = profile.CreatedAt,
            UpdatedAt = profile.UpdatedAt
        }, ct).ConfigureAwait(false);
    }

    internal static float CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length) return -1f;
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom <= 1e-12 ? 0f : (float)(dot / denom);
    }

    private static float ComputeProfileSimilarity(float[] query, IReadOnlyList<float[]> profileEmbeddings)
    {
        float sum = 0;
        foreach (var e in profileEmbeddings)
            sum += CosineSimilarity(query, e);
        return sum / profileEmbeddings.Count;
    }

    private static float ComputeAveragePairwiseCosine(IReadOnlyList<float[]> vectors)
    {
        if (vectors.Count < 2) return 1f;
        double total = 0;
        int pairs = 0;
        for (int i = 0; i < vectors.Count; i++)
        {
            for (int j = i + 1; j < vectors.Count; j++)
            {
                total += CosineSimilarity(vectors[i], vectors[j]);
                pairs++;
            }
        }
        return pairs == 0 ? 1f : (float)(total / pairs);
    }

    private static float[] NormalizeVector(float[] v)
    {
        double norm = Math.Sqrt(v.Sum(x => (double)x * x));
        if (norm <= 1e-12) return v.ToArray();
        var result = new float[v.Length];
        for (int i = 0; i < v.Length; i++)
            result[i] = (float)(v[i] / norm);
        return result;
    }
}
