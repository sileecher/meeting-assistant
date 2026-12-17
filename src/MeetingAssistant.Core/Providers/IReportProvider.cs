using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public sealed record ReportGenerationRequest(
    string MeetingTitle,
    DateOnly MeetingDate,
    IReadOnlyList<SpeakerRecord> ActiveSpeakers,
    IReadOnlyList<TranscriptSegment> ActiveSegments,
    bool IsMeetingDateVerified = false,
    string? TranscriptRunId = null,
    IReadOnlyDictionary<string, string>? PersonalMaskingMap = null,
    bool UseShortSpeakerIds = false)
{
    public static ReportGenerationRequest FromTranscript(
        MeetingRecord meeting,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        IReadOnlyDictionary<string, string>? personalMaskingMap = null,
        bool useShortSpeakerIds = false)
    {
        var activeSpeakers = speakers.Where(s => !s.IsFiltered && string.IsNullOrEmpty(s.MergedIntoSpeakerId)).ToArray();
        var activeSpeakerIds = activeSpeakers.Select(s => s.Id).ToHashSet();
        var activeSegments = segments
            .Where(s => !s.IsFiller && !s.IsExcludedFromReport && !s.IsRedacted && activeSpeakerIds.Contains(s.SpeakerId))
            .ToArray();
        var contributingSpeakers = activeSegments.Select(s => s.SpeakerId).ToHashSet();
        return new ReportGenerationRequest(
            meeting.Title,
            meeting.MeetingDate,
            activeSpeakers.Where(s => contributingSpeakers.Contains(s.Id)).ToArray(),
            activeSegments,
            IsMeetingDateVerified: meeting.IsMeetingDateVerified,
            TranscriptRunId: meeting.ActiveTranscriptRunId,
            PersonalMaskingMap: personalMaskingMap,
            UseShortSpeakerIds: useShortSpeakerIds);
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
