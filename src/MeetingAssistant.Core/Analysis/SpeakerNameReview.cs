using System.Text.RegularExpressions;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Analysis;

public static class SpeakerNameReview
{
    // Resolve ownership from the cited row. The model cannot choose a different speaker ID.
    public static List<SpeakerNameSuggestion> Validate(
        IEnumerable<SpeakerNameSuggestion> candidates,
        IReadOnlyDictionary<long, TranscriptSegment> rows, PreparedTranscript view)
    {
        if (view.WasMasked || view.EffectiveTextBySegmentId is not { } included) return [];
        return candidates.Where(c =>
                rows.TryGetValue(c.SegmentId, out var row) && !row.IsRedacted && !row.IsExcludedFromReport &&
                !string.IsNullOrWhiteSpace(row.SpeakerId) &&
                included.TryGetValue(c.SegmentId, out var text) && IsSupported(c, text))
            .GroupBy(c => rows[c.SegmentId].SpeakerId)
            .Where(g => g.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .Select(g => g.First())
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .Select(g => g.First()).ToList();
    }

    public static bool IsSupported(SpeakerNameSuggestion candidate, string text)
    {
        var (_, name, quote) = candidate;
        if (name is not { Length: >= 2 and <= 80 } || quote is not { Length: >= 3 and <= 240 } ||
            !Regex.IsMatch(name, @"\A\p{L}[\p{L}\p{M}'’-]*(?: \p{L}[\p{L}\p{M}'’-]*){0,3}\z") ||
            !text.Contains(quote, StringComparison.Ordinal) || !quote.Contains(name, StringComparison.Ordinal))
            return false;

        // Require an actual introduction at a sentence boundary, including the end of the name.
        var intro = @"(?:^|[.!?]\s+)(?:(?:hello|hi|merhaba|selam)[\s,!]+)?(?:ben(?:im ad[ıi]m)?|ad[ıi]m|my name is|i am|i['’]m)\s+"
            + Regex.Escape(name) + @"(?=$|[.,!?;])";
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        return Regex.IsMatch(quote, intro, options) && Regex.IsMatch(text, intro, options);
    }
}
