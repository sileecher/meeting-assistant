using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

public sealed record ReportValidationOutcome(
    BilingualMeetingReport SanitizedReport,
    int InvalidCitationCount,
    int UnverifiedItemCount);

public sealed class ReportValidator
{
    private static readonly Regex EnglishWeekdays = new(
        @"\b(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TurkishWeekdays = new(
        @"\b(?:pazartesi|sal[ıi]|çarşamba|perşembe|cuma|cumartesi|pazar)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] TurkishDayNames = { "pazar", "pazartesi", "salı", "çarşamba", "perşembe", "cuma", "cumartesi" };
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    public ReportValidationOutcome ValidateAndSanitize(BilingualMeetingReport report, ReportGenerationRequest request)
    {
        var segments = request.ActiveSegments.ToDictionary(s => s.Id);
        var speakers = request.ActiveSpeakers.ToDictionary(s => s.Id);
        int invalidCitations = 0;
        int unverifiedItems = 0;

        foreach (var item in report.GetEvidenceItems())
        {
            var supplied = item.Evidence.Count;
            item.Evidence = item.Evidence
                .Where(citation => !string.IsNullOrWhiteSpace(citation.Quote)
                    && segments.TryGetValue(citation.SegmentId, out var segment)
                    && segment.EffectiveText.Contains(citation.Quote, StringComparison.Ordinal))
                .Distinct()
                .ToList();
            int rejected = supplied - item.Evidence.Count;
            if (supplied == 0)
                rejected = item.EvidenceSegmentIds.Count;
            invalidCitations += rejected;
            item.EvidenceSegmentIds = item.Evidence.Select(c => c.SegmentId).Distinct().ToList();

            bool fieldsValid = item switch
            {
                SpeakerViewpoint viewpoint => ValidateViewpoint(viewpoint, speakers, segments),
                ReportActionItem action => ValidateAction(action, speakers, segments),
                GroundedStatement statement => HasConsistentText(statement.Text),
                _ => false
            };

            item.Unverified = item.Unverified || item.Evidence.Count == 0 || rejected > 0 || !fieldsValid;
            if (item.Unverified)
                unverifiedItems++;
        }

        return new ReportValidationOutcome(report, invalidCitations, unverifiedItems);
    }

    private static bool ValidateViewpoint(
        SpeakerViewpoint viewpoint, IReadOnlyDictionary<string, SpeakerRecord> speakers,
        IReadOnlyDictionary<long, TranscriptSegment> segments)
    {
        if (viewpoint.SpeakerId is null || !speakers.TryGetValue(viewpoint.SpeakerId, out var speaker))
        {
            viewpoint.SpeakerName = "—";
            return false;
        }

        viewpoint.SpeakerName = speaker.DisplayName;
        return HasConsistentText(viewpoint.Stance)
            && viewpoint.Evidence.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id);
    }

    private static bool ValidateAction(
        ReportActionItem action, IReadOnlyDictionary<string, SpeakerRecord> speakers,
        IReadOnlyDictionary<long, TranscriptSegment> segments)
    {
        bool valid = HasConsistentText(action.Task);
        action.Assignee = null;
        if (action.AssigneeSpeakerId is not null)
        {
            if (speakers.TryGetValue(action.AssigneeSpeakerId, out var speaker) &&
                action.Evidence.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id ||
                    c.Quote.Contains(speaker.DisplayName, StringComparison.OrdinalIgnoreCase)))
                action.Assignee = speaker.DisplayName;
            else
                valid = false;
        }

        action.DueDateIso = null;
        if (!string.IsNullOrWhiteSpace(action.DueDateText))
        {
            if (!action.Evidence.Any(c => c.Quote.Contains(action.DueDateText, StringComparison.OrdinalIgnoreCase)))
            {
                action.DueDateText = null;
                return false;
            }
            if (DateOnly.TryParseExact(action.DueDateText.Trim(), new[] { "yyyy-MM-dd", "d.M.yyyy" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                action.DueDateIso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return valid;
    }

    // Structural checks catch some cross-language conflicts. The source audio remains available for review.
    private static bool HasConsistentText(LocalizedText text)
    {
        if (string.IsNullOrWhiteSpace(text.Tr) || string.IsNullOrWhiteSpace(text.En))
            return false;

        var trDays = TurkishWeekdays.Matches(text.Tr)
            .Select(match => Array.IndexOf(TurkishDayNames, match.Value.ToLower(TurkishCulture).Replace("sali", "salı")))
            .Where(day => day >= 0)
            .ToHashSet();
        var enDays = EnglishWeekdays.Matches(text.En)
            .Select(match => (int)Enum.Parse<DayOfWeek>(match.Value, ignoreCase: true))
            .ToHashSet();
        return trDays.Count == 0 || enDays.Count == 0 || trDays.SetEquals(enDays);
    }

    public string ComputeInputFingerprint(ReportGenerationRequest request)
    {
        var snapshot = new
        {
            request.MeetingTitle,
            request.MeetingDate,
            Speakers = request.ActiveSpeakers.OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new { s.Id, s.DisplayName, s.NeedsReview }),
            Segments = request.ActiveSegments.OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
                .Select(s => new { s.Id, s.SpeakerId, s.SourceMode, s.StartMs, s.EndMs, s.PrimaryLanguage, s.EffectiveText })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)));
    }
}
