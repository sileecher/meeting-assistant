namespace MeetingAssistant.Core.Providers;

public sealed record DiarizationSegment(long StartMs, long EndMs, int SpeakerIndex);

public sealed record DiarizationOptions(
    int? ExpectedSpeakerCount = null,
    float ClusterThreshold = 0.50f,
    int? MaxThreads = null);

public sealed record DiarizationResult(
    IReadOnlyList<DiarizationSegment> Segments,
    int SpeakerCount,
    bool Succeeded,
    string? FallbackReason = null);

/// <summary>
/// Local offline speaker diarization contract. Produces anonymous, timestamped speaker intervals
/// on CPU without external network calls or real-world identity inference.
/// </summary>
public interface ISpeakerDiarizer
{
    Task<DiarizationResult> DiarizeAsync(
        string audioPath,
        DiarizationOptions options,
        IProgress<string>? stageProgress = null,
        CancellationToken ct = default);
}
