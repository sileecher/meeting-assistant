using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Analysis;

public sealed record PreparedTranscript(string Json, IReadOnlyList<long> ExcludedSegmentIds);

/// <summary>Creates a detached, deterministic request view; never edits stored records.</summary>
public static class TranscriptPreparation
{
    public const string Version = "compact-transcript-v1";
    public static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    public static PreparedTranscript Prepare(ReportGenerationRequest request)
    {
        if (request.ActiveSegments.Select(s => s.Id).Distinct().Count() != request.ActiveSegments.Count ||
            request.ActiveSpeakers.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != request.ActiveSpeakers.Count)
            throw new ArgumentException("Segment and speaker identifiers must be unique.");
        var speakers = request.ActiveSpeakers.Where(s => !s.IsFiltered && string.IsNullOrEmpty(s.MergedIntoSpeakerId))
            .ToDictionary(s => s.Id, StringComparer.Ordinal);
        var segments = request.ActiveSegments.Where(s => !s.IsExcludedFromReport && !s.IsFiller && speakers.ContainsKey(s.SpeakerId))
            .OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id).ToArray();
        if (segments.Any(s => s.StartMs < 0 || s.EndMs < s.StartMs || string.IsNullOrWhiteSpace(s.EffectiveText)))
            throw new ArgumentException("Included segments require valid timestamps and nonempty text.");
        var contributing = segments.Select(s => s.SpeakerId).ToHashSet(StringComparer.Ordinal);
        var payload = new
        {
            meeting_title = Normalize(request.MeetingTitle),
            meeting_date = request.MeetingDate,
            speakers = speakers.Values.Where(s => contributing.Contains(s.Id)).OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new { id = s.Id, name = Normalize(s.DisplayName), needs_review = s.NeedsReview }),
            // Table columns avoid repeating metadata keys or display names for each utterance.
            columns = new[] { "segment_id", "start_ms", "end_ms", "speaker_id", "text" },
            transcript = segments.Select(s => new object[] { s.Id, s.StartMs, s.EndMs, s.SpeakerId, Normalize(s.EffectiveText) })
        };
        var included = segments.Select(s => s.Id).ToHashSet();
        return new PreparedTranscript(JsonSerializer.Serialize(payload, new JsonSerializerOptions
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
            request.ActiveSegments.Where(s => !included.Contains(s.Id)).Select(s => s.Id).Order().ToArray());
    }
}
