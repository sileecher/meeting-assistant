using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public sealed class AsyncSttOptions
{
    public string Language { get; init; } = "auto";
    public IProgress<string>? StageProgress { get; init; }
    public AudioChannelKind Channel { get; init; } = AudioChannelKind.Single;
    public bool EnableSpeakerDiarization { get; init; } = true;
    public bool EnableLanguageIdentification { get; init; } = true;
    public StructuredGlossary? Glossary { get; init; }
}

public sealed record AsyncSttToken(
    string Text,
    long StartMs,
    long EndMs,
    string? Speaker,
    string? Language,
    double? Confidence = null,
    TokenTimingPrecision TimingPrecision = TokenTimingPrecision.Segment,
    int? Sequence = null,
    IReadOnlyList<SegmentReviewReason>? ReviewHints = null);

// The first field is retained for deserializing historical per-track database records.
public sealed record AsyncSttTranscriptResult(
    string ExternalJobId,
    IReadOnlyList<AsyncSttToken> Tokens,
    string? Text = null);

/// <summary>
/// Direct local inference. No upload, remote job, polling or cleanup operations.
/// </summary>
public interface IAsyncSttProvider
{
    string ProviderName { get; }

    Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options,
        IProgress<int>? progress = null, CancellationToken ct = default);
}
