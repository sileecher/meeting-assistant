using System.Text.Json.Serialization;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public interface IVoiceProfileProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

public interface IVoiceEmbeddingExtractor
{
    string ModelVersion { get; }
    bool IsSupported { get; }
    Task<float[]?> ExtractEmbeddingAsync(float[] mono16kSamples, CancellationToken ct = default);
}

public sealed class VoiceProfileRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string ModelVersion { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public int SampleCount { get; set; }
    public List<float[]> Embeddings { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class StoredVoiceProfileRow
{
    public string Id { get; set; } = string.Empty;
    public byte[] EncryptedPayload { get; set; } = Array.Empty<byte>();
    public string ModelVersion { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public int SampleCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VoiceProfileMatchStatus
{
    Disabled,
    ModelUnavailable,
    AlreadyVerified,
    InsufficientCleanSamples,
    InconsistentSpeakerCluster,
    NoMatch,
    AmbiguousCandidates,
    PossibleMatch
}

public sealed record VoiceProfileMatchOutcome(
    VoiceProfileMatchStatus Status,
    string? MatchedProfileId = null,
    string? MatchedProfileName = null,
    int EvaluatedSegmentCount = 0,
    string? Reason = null);

public sealed record VoiceSampleSlice(
    TranscriptSegment Segment,
    float[] Mono16kSamples);

public static class VoiceProfileSampleValidator
{
    public const long MinSingleSegmentDurationMs = 1_500;
    public const long MinTotalCleanDurationMs = 2_500;
    public const float MinRmsEnergy = 0.003f;

    public static bool IsCleanEligibleSegment(TranscriptSegment segment, float[] samples, out string? rejectionReason)
    {
        rejectionReason = null;
        if (segment.IsFiller || segment.IsRedacted)
        {
            rejectionReason = "filler_or_redacted";
            return false;
        }
        long durMs = segment.EndMs - segment.StartMs;
        if (durMs < MinSingleSegmentDurationMs)
        {
            rejectionReason = "segment_too_short";
            return false;
        }
        var reasons = segment.GetReviewReasons();
        if (reasons.Contains(SegmentReviewReason.NonSpeech) ||
            reasons.Contains(SegmentReviewReason.OverlappingSpeech) ||
            reasons.Contains(SegmentReviewReason.PossibleSpeakerChange) ||
            reasons.Contains(SegmentReviewReason.UnknownSpeaker))
        {
            rejectionReason = "segment_flagged_unclean";
            return false;
        }
        if (samples is null || samples.Length < 16000) // at least 1s of 16kHz PCM
        {
            rejectionReason = "audio_too_short";
            return false;
        }
        double sumSq = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float s = samples[i];
            if (!float.IsFinite(s))
            {
                rejectionReason = "corrupt_audio";
                return false;
            }
            sumSq += s * s;
        }
        double rms = Math.Sqrt(sumSq / samples.Length);
        if (rms < MinRmsEnergy)
        {
            rejectionReason = "silent_audio";
            return false;
        }
        return true;
    }
}
