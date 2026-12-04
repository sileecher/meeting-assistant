using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public sealed record ReportGenerationRequest(
    string MeetingTitle,
    DateOnly MeetingDate,
    IReadOnlyList<SpeakerRecord> ActiveSpeakers,
    IReadOnlyList<TranscriptSegment> ActiveSegments)
{
    public static ReportGenerationRequest FromTranscript(
        MeetingRecord meeting, IReadOnlyList<SpeakerRecord> speakers, IReadOnlyList<TranscriptSegment> segments)
    {
        var activeSpeakers = speakers.Where(s => !s.IsFiltered && string.IsNullOrEmpty(s.MergedIntoSpeakerId)).ToArray();
        var activeSpeakerIds = activeSpeakers.Select(s => s.Id).ToHashSet();
        var activeSegments = segments
            .Where(s => !s.IsFiller && !s.IsExcludedFromReport && activeSpeakerIds.Contains(s.SpeakerId))
            .ToArray();
        var contributingSpeakers = activeSegments.Select(s => s.SpeakerId).ToHashSet();
        return new ReportGenerationRequest(meeting.Title, meeting.MeetingDate,
            activeSpeakers.Where(s => contributingSpeakers.Contains(s.Id)).ToArray(), activeSegments);
    }
}

public sealed record ReportGenerationResult(
    BilingualMeetingReport Report,
    string RawJson,
    string ModelName);

public interface IReportProvider
{
    string ModelName { get; }
    Task<ReportGenerationResult> GenerateBilingualReportAsync(
        ReportGenerationRequest request,
        CancellationToken ct = default);
}
