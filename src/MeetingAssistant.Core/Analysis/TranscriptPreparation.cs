using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Analysis;

public sealed record PreparedTranscript(
    string Json,
    IReadOnlyList<long> ExcludedSegmentIds,
    IReadOnlyList<long>? IncludedSegmentIds = null,
    IReadOnlyDictionary<long, string>? EffectiveTextBySegmentId = null,
    IReadOnlyDictionary<string, string>? ShortToRealSpeakerId = null,
    IReadOnlyDictionary<string, string>? RealToShortSpeakerId = null,
    bool WasMasked = false,
    string? MaskingFingerprint = null,
    string? TranscriptRunId = null,
    string? ViewHash = null)
{
    public IReadOnlyList<long> IncludedIds => IncludedSegmentIds ?? Array.Empty<long>();

    public string ResolveSpeakerId(string candidateId)
    {
        if (ShortToRealSpeakerId is not null && ShortToRealSpeakerId.TryGetValue(candidateId, out var realId))
            return realId;
        return candidateId;
    }
}

/// <summary>Creates a single detached, immutable, deterministic submission view shared by preview, budget, request, validation, and cache.</summary>
public static class TranscriptPreparation
{
    public const string Version = "compact-transcript-v2";

    public static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    public static string ApplyPersonalMasking(string text, IReadOnlyDictionary<string, string>? maskingMap)
    {
        if (string.IsNullOrEmpty(text) || maskingMap is null || maskingMap.Count == 0)
            return text;

        var result = text;
        // Replace longest keys first to prevent partial-name corruption.
        foreach (var pair in maskingMap
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .OrderByDescending(kv => kv.Key.Length)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var pattern = Regex.Escape(pair.Key.Trim());
            result = Regex.Replace(result, pattern, pair.Value.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return result;
    }

    public static PreparedTranscript Prepare(ReportGenerationRequest request)
    {
        if (request.ActiveSegments.Select(s => s.Id).Distinct().Count() != request.ActiveSegments.Count ||
            request.ActiveSpeakers.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != request.ActiveSpeakers.Count)
            throw new ArgumentException("Segment and speaker identifiers must be unique.");

        var speakers = request.ActiveSpeakers
            .Where(s => !s.IsFiltered && string.IsNullOrEmpty(s.MergedIntoSpeakerId))
            .ToDictionary(s => s.Id, StringComparer.Ordinal);

        var segments = request.ActiveSegments
            .Where(s => !s.IsExcludedFromReport && !s.IsFiller && !s.IsRedacted && speakers.ContainsKey(s.SpeakerId))
            .OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
            .ToArray();

        if (segments.Any(s => s.StartMs < 0 || s.EndMs < s.StartMs || string.IsNullOrWhiteSpace(s.EffectiveText)))
            throw new ArgumentException("Included segments require valid timestamps and nonempty text.");

        var contributing = segments.Select(s => s.SpeakerId).ToHashSet(StringComparer.Ordinal);
        var orderedContributingSpeakers = speakers.Values
            .Where(s => contributing.Contains(s.Id))
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

        var shortToReal = new Dictionary<string, string>(StringComparer.Ordinal);
        var realToShort = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < orderedContributingSpeakers.Length; i++)
        {
            var realId = orderedContributingSpeakers[i].Id;
            var emittedId = request.UseShortSpeakerIds ? $"S{i + 1}" : realId;
            shortToReal[emittedId] = realId;
            realToShort[realId] = emittedId;
        }

        var maskMap = request.PersonalMaskingMap;
        bool wasMasked = maskMap is { Count: > 0 } && maskMap.Any(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value));
        string? maskingFingerprint = wasMasked
            ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                maskMap!.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new { k = kv.Key.Trim(), v = kv.Value.Trim() })))).ToLowerInvariant()
            : null;

        var effectiveTextBySeg = new Dictionary<long, string>(segments.Length);
        var rows = new List<object[]>(segments.Length);
        foreach (var s in segments)
        {
            var rawMasked = wasMasked ? ApplyPersonalMasking(s.EffectiveText, maskMap) : s.EffectiveText;
            effectiveTextBySeg[s.Id] = rawMasked;
            var reasons = s.GetReviewReasons().Select(r => r.ToString()).ToArray();
            bool rowNeedsReview = s.NeedsReview || speakers[s.SpeakerId].NeedsReview;
            rows.Add(new object[]
            {
                s.Id,
                s.StartMs,
                s.EndMs,
                realToShort[s.SpeakerId],
                Normalize(rawMasked),
                rowNeedsReview,
                reasons
            });
        }

        var payload = new Dictionary<string, object?>
        {
            ["meeting_title"] = Normalize(wasMasked ? ApplyPersonalMasking(request.MeetingTitle, maskMap) : request.MeetingTitle),
            ["meeting_date"] = request.MeetingDate,
            ["meeting_date_verified"] = request.IsMeetingDateVerified,
            ["speakers"] = orderedContributingSpeakers.Select(s => new
            {
                id = realToShort[s.Id],
                name = Normalize(wasMasked ? ApplyPersonalMasking(s.DisplayName, maskMap) : s.DisplayName),
                needs_review = s.NeedsReview
            }).ToArray(),
            ["columns"] = new[] { "segment_id", "start_ms", "end_ms", "speaker_id", "text", "needs_review", "review_reasons" },
            ["transcript"] = rows
        };
        if (!string.IsNullOrWhiteSpace(request.TranscriptRunId))
            payload["transcript_run_id"] = request.TranscriptRunId;

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var included = segments.Select(s => s.Id).ToHashSet();
        var excludedIds = request.ActiveSegments.Where(s => !included.Contains(s.Id)).Select(s => s.Id).Order().ToArray();
        var includedIds = segments.Select(s => s.Id).Order().ToArray();
        var viewHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json + "|" + (maskingFingerprint ?? "")))).ToLowerInvariant();

        return new PreparedTranscript(
            Json: json,
            ExcludedSegmentIds: excludedIds,
            IncludedSegmentIds: includedIds,
            EffectiveTextBySegmentId: effectiveTextBySeg,
            ShortToRealSpeakerId: shortToReal,
            RealToShortSpeakerId: realToShort,
            WasMasked: wasMasked,
            MaskingFingerprint: maskingFingerprint,
            TranscriptRunId: request.TranscriptRunId,
            ViewHash: viewHash);
    }
}
