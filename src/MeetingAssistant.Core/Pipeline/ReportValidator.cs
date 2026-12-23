using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

public sealed record ReportValidationOutcome(
    BilingualMeetingReport SanitizedReport,
    int InvalidCitationCount,
    int UnverifiedItemCount,
    IReadOnlyList<ReportReviewNotice>? Notices = null);

public sealed class ReportValidator
{
    private static readonly Regex EnglishWeekdays = new(
        @"\b(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TurkishWeekdays = new(
        @"\b(?:pazartesi|sal[ıi]|çarşamba|perşembe|cuma|cumartesi|pazar)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly string[] TurkishDayNames = { "pazar", "pazartesi", "salı", "çarşamba", "perşembe", "cuma", "cumartesi" };
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly Regex DigitNumberRegex = new(@"\b\d+(?:[.,]\d+)?\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Dictionary<string, int> TurkishNumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sıfır"] = 0, ["bir"] = 1, ["iki"] = 2, ["üç"] = 3, ["dört"] = 4, ["beş"] = 5,
        ["altı"] = 6, ["yedi"] = 7, ["sekiz"] = 8, ["dokuz"] = 9, ["on"] = 10,
        ["yirmi"] = 20, ["otuz"] = 30, ["kırk"] = 40, ["elli"] = 50,
        ["altmış"] = 60, ["yetmiş"] = 70, ["seksen"] = 80, ["doksan"] = 90, ["yüz"] = 100
    };

    private static readonly Dictionary<string, int> EnglishNumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
        ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
        ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15,
        ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
        ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90, ["hundred"] = 100
    };

    private static readonly Regex WordTokenRegex = new(@"\b[\p{L}]+\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EnglishNegationRegex = new(
        @"\b(?:not|no|never|don't|doesn't|didn't|won't|wouldn't|cannot|can't|couldn't|shouldn't|without|refuse|refused|reject|rejected|cancel|cancelled|canceled|decline|declined|avoid|skip|omit|exclude|excluded|disagree|disagreed|against)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TurkishNegationRegex = new(
        @"\b(?:değil\w*|yok\w*|hayır|asla|hiç|iptal\w*|reddedil\w*|reddet\w*|karşı|katılmıyorum|istemiyoruz|olmayacak|olmasın|gerek\s+yok)\b|(?:m[ae]y[ae]c[ae][kğ]\w*|m[ae]m[ae](?:s[ıi]\w*|y[aeıi]\w*)?\b|m[ae]d[ıiuü]\w*|m[ıiuü]yor\w*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Lexical avoidance / prevention / completeness expressions that faithfully paraphrase a negated source clause
    // (e.g. "preventing illness" / "korunma" for "not getting sick"; "see all orders" / "sorun" for "cannot be any limits").
    private static readonly Regex EnglishLexicalAvoidanceRegex = new(
        @"\b(?:prevent\w*|avoid\w*|omit\w*|leav\w+\s+out|left\s+out|keep\s+out|drop\w*|remov\w*|eliminat\w*|protect\w*|problem\w*|issue\w*|break\w*|unconfirmed|unresolved|see\s+(?:all|everything))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TurkishLexicalAvoidanceRegex = new(
        @"\b(?:korun\w*|önle\w*|kaçın\w*|vazgeç\w*|hariç|bırak\w*|çıkarm\w*|kaldır\w*|engel\w*|sorun\w*|problem\w*|kesinleşmedi|belirsiz|tüm\w*|hepsi\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public ReportValidationOutcome ValidateAndSanitize(
        BilingualMeetingReport report,
        ReportGenerationRequest request,
        PreparedTranscript? precomputedView = null)
    {
        var prepared = precomputedView ?? TranscriptPreparation.Prepare(request);
        var orderedSegments = request.ActiveSegments
            .OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
            .ToList();
        var segments = orderedSegments.ToDictionary(s => s.Id);
        report.SpeakerNameSuggestions = SpeakerNameReview.Validate(report.SpeakerNameSuggestions, segments, prepared);
        var speakers = request.ActiveSpeakers.ToDictionary(s => s.Id);
        int invalidCitations = 0;
        int unverifiedItems = 0;
        var notices = new List<ReportReviewNotice>();

        // Validate top-level v2 evidence arrays when present (keeping legacy v1 reports readable)
        if (report.MeetingTypeEvidence.Count > 0)
            report.MeetingTypeEvidence = SanitizeCitations(report.MeetingTypeEvidence, segments, prepared, ref invalidCitations);
        if (report.ExecutiveSummaryEvidence.Count > 0)
            report.ExecutiveSummaryEvidence = SanitizeCitations(report.ExecutiveSummaryEvidence, segments, prepared, ref invalidCitations);

        var rationaleConflicts = DetectSemanticConflicts(report.MeetingTypeRationale, report.MeetingTypeEvidence);
        if (rationaleConflicts.Count > 0)
        {
            unverifiedItems++;
            foreach (var c in rationaleConflicts)
                notices.Add(new("$.meeting_type_rationale", c, AppText.Get("Report.SemanticCheckRequired"), report.MeetingTypeEvidence.FirstOrDefault()?.Quote));
        }

        var summaryConflicts = DetectSemanticConflicts(report.ExecutiveSummary, report.ExecutiveSummaryEvidence);
        if (summaryConflicts.Count > 0)
        {
            unverifiedItems++;
            foreach (var c in summaryConflicts)
                notices.Add(new("$.executive_summary", c, AppText.Get("Report.SemanticCheckRequired"), report.ExecutiveSummaryEvidence.FirstOrDefault()?.Quote));
        }

        foreach (var topic in report.Topics)
        {
            if (topic.Evidence.Count > 0)
            {
                int before = topic.Evidence.Count;
                topic.Evidence = SanitizeCitations(topic.Evidence, segments, prepared, ref invalidCitations);
                if (topic.Evidence.Count == 0 || topic.Evidence.Count < before ||
                    topic.Evidence.All(c => StructuredReportValidator.IsNonSubstantiveEvidenceQuote(c.Quote)))
                    topic.Unverified = true;
            }
            var topicConflicts = DetectSemanticConflicts(topic.Summary, topic.Evidence);
            if (topicConflicts.Count > 0)
            {
                topic.Unverified = true;
                foreach (var c in topicConflicts)
                    notices.Add(new("$.topics", c, AppText.Get("Report.SemanticCheckRequired"), topic.Evidence.FirstOrDefault()?.Quote));
            }
        }

        int idx = 0;
        foreach (var item in report.GetEvidenceItems())
        {
            string path = $"$.evidence_items[{idx++}]";
            var itemNotices = new List<ReportReviewNotice>();
            var supplied = item.Evidence.Count;
            item.Evidence = SanitizeCitations(item.Evidence, segments, prepared, ref invalidCitations);
            int rejected = supplied - item.Evidence.Count;
            if (supplied == 0)
                rejected = item.EvidenceSegmentIds.Count;
            item.EvidenceSegmentIds = item.Evidence.Select(c => c.SegmentId).Distinct().ToList();

            bool irrelevant = item.Evidence.Count > 0 && item.Evidence.All(c => StructuredReportValidator.IsNonSubstantiveEvidenceQuote(c.Quote));
            if (irrelevant)
                itemNotices.Add(new(path, "irrelevant_evidence", AppText.Get("Report.SemanticCheckRequired"), item.Evidence[0].Quote, IsBlocking: true));

            bool fieldsValid = item switch
            {
                SpeakerViewpoint viewpoint => ValidateViewpoint(viewpoint, speakers, segments, prepared, path, itemNotices),
                ReportActionItem action => ValidateAction(action, speakers, segments, prepared, path, itemNotices),
                GroundedStatement statement => ValidateStatement(statement, report.OpenQuestions.Contains(statement), orderedSegments, segments, path, itemNotices),
                _ => false
            };

            if (itemNotices.Count > 0)
            {
                item.ReviewNotices = itemNotices;
                notices.AddRange(itemNotices);
            }

            item.Unverified = item.Unverified || item.Evidence.Count == 0 || rejected > 0 || irrelevant || !fieldsValid || itemNotices.Count > 0;
            if (item.Unverified)
                unverifiedItems++;
        }

        if (notices.Count > 0)
            report.ReviewNotices = notices;

        return new ReportValidationOutcome(report, invalidCitations, unverifiedItems, notices);
    }

    private static List<EvidenceCitation> SanitizeCitations(
        IReadOnlyList<EvidenceCitation> citations,
        IReadOnlyDictionary<long, TranscriptSegment> segments,
        PreparedTranscript prepared,
        ref int invalidCitations)
    {
        var valid = new List<EvidenceCitation>();
        foreach (var citation in citations)
        {
            if (string.IsNullOrWhiteSpace(citation.Quote) || !segments.TryGetValue(citation.SegmentId, out var segment))
            {
                invalidCitations++;
                continue;
            }
            var expectedText = prepared.EffectiveTextBySegmentId is not null &&
                prepared.EffectiveTextBySegmentId.TryGetValue(segment.Id, out var masked)
                ? masked
                : segment.EffectiveText;
            if (!expectedText.Contains(citation.Quote, StringComparison.Ordinal))
            {
                invalidCitations++;
                continue;
            }
            if (!valid.Contains(citation))
                valid.Add(citation);
        }
        return valid;
    }

    private static bool ValidateViewpoint(
        SpeakerViewpoint viewpoint,
        IReadOnlyDictionary<string, SpeakerRecord> speakers,
        IReadOnlyDictionary<long, TranscriptSegment> segments,
        PreparedTranscript prepared,
        string path,
        List<ReportReviewNotice> notices)
    {
        var resolvedId = viewpoint.SpeakerId is null ? null : prepared.ResolveSpeakerId(viewpoint.SpeakerId);
        viewpoint.SpeakerId = resolvedId;
        if (resolvedId is null || !speakers.TryGetValue(resolvedId, out var speaker))
        {
            viewpoint.SpeakerName = "—";
            return false;
        }

        viewpoint.SpeakerName = speaker.DisplayName;
        AddSemanticNotices(viewpoint.Stance, viewpoint.Evidence, path, notices);
        return HasConsistentText(viewpoint.Stance)
            && viewpoint.Evidence.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id);
    }

    private static bool ValidateAction(
        ReportActionItem action,
        IReadOnlyDictionary<string, SpeakerRecord> speakers,
        IReadOnlyDictionary<long, TranscriptSegment> segments,
        PreparedTranscript prepared,
        string path,
        List<ReportReviewNotice> notices)
    {
        bool valid = HasConsistentText(action.Task);
        AddSemanticNotices(action.Task, action.Evidence, path, notices);

        if (action.Evidence.Count > 0 && StructuredReportValidator.IsTentativeWithoutCommitment(action.Evidence))
        {
            notices.Add(new(path, "tentative_action_commitment", AppText.Get("Report.SemanticCheckRequired"), action.Evidence[0].Quote, IsBlocking: true));
            valid = false;
        }

        action.Assignee = null;
        if (action.AssigneeSpeakerId is not null)
        {
            var resolvedId = prepared.ResolveSpeakerId(action.AssigneeSpeakerId);
            action.AssigneeSpeakerId = resolvedId;
            if (speakers.TryGetValue(resolvedId, out var speaker) &&
                !StructuredReportValidator.IsAttributionUncertain(speaker, action.Evidence, segments) &&
                action.Evidence.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id ||
                    c.Quote.Contains(speaker.DisplayName, StringComparison.OrdinalIgnoreCase)))
            {
                action.Assignee = speaker.DisplayName;
            }
            else
            {
                action.AssigneeSpeakerId = null;
                notices.Add(new(path, "uncertain_assignee", AppText.Get("Report.SemanticCheckRequired"), action.Evidence.FirstOrDefault()?.Quote, IsBlocking: true));
                valid = false;
            }
        }

        action.DueDateIso = null;
        if (!string.IsNullOrWhiteSpace(action.DueDateText))
        {
            if (StructuredReportValidator.IsNonDeadlineQuantity(action.DueDateText) ||
                !action.Evidence.Any(c => c.Quote.Contains(action.DueDateText, StringComparison.OrdinalIgnoreCase)))
            {
                action.DueDateText = null;
                notices.Add(new(path, "unsupported_deadline", AppText.Get("Report.SemanticCheckRequired"), action.Evidence.FirstOrDefault()?.Quote, IsBlocking: true));
                return false;
            }
            if (DateOnly.TryParseExact(action.DueDateText.Trim(), new[] { "yyyy-MM-dd", "d.M.yyyy" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                action.DueDateIso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return valid;
    }

    private static bool ValidateStatement(
        GroundedStatement statement,
        bool isOpenQuestion,
        IReadOnlyList<TranscriptSegment> orderedSegments,
        IReadOnlyDictionary<long, TranscriptSegment> segments,
        string path,
        List<ReportReviewNotice> notices)
    {
        AddSemanticNotices(statement.Text, statement.Evidence, path, notices);
        if (isOpenQuestion && statement.Evidence.Any(c =>
            segments.TryGetValue(c.SegmentId, out var seg) &&
            StructuredReportValidator.IsQuestionResolvedInTranscript(orderedSegments, seg, c.Quote)))
        {
            notices.Add(new(path, "resolved_question_in_open_questions", AppText.Get("Report.SemanticCheckRequired"), statement.Evidence[0].Quote));
            return false;
        }
        return HasConsistentText(statement.Text);
    }

    private static void AddSemanticNotices(
        LocalizedText text, IReadOnlyList<EvidenceCitation> citations, string path, List<ReportReviewNotice> notices)
    {
        foreach (var code in DetectSemanticConflicts(text, citations))
            notices.Add(new(path, code, AppText.Get("Report.SemanticCheckRequired"), citations.FirstOrDefault()?.Quote));
    }

    /// <summary>
    /// Stage 2 heuristic conflict detector: catches weekday mismatches, number/quantity mismatches,
    /// cross-language polarity conflicts, and source-vs-claim polarity inversions.
    /// Does NOT guarantee semantic truth; surfaces clear review notices for human verification.
    /// </summary>
    public static IReadOnlyList<string> DetectSemanticConflicts(
        LocalizedText text,
        IReadOnlyList<EvidenceCitation> citations,
        bool checkSourcePolarity = true)
    {
        var conflicts = new List<string>();
        if (string.IsNullOrWhiteSpace(text.Tr) || string.IsNullOrWhiteSpace(text.En))
            return conflicts;

        // 1. Weekday conflict (e.g. TR pazartesi / EN Friday)
        if (HasWeekdayConflict(text))
            conflicts.Add("bilingual_weekday_mismatch");

        // 2. Number / quantity conflict (e.g. TR yedi gün / EN 70 days)
        var trNums = ExtractNormalizedNumbers(text.Tr, isTurkish: true);
        var enNums = ExtractNormalizedNumbers(text.En, isTurkish: false);
        if (trNums.Count > 0 && enNums.Count > 0 && !trNums.SetEquals(enNums))
            conflicts.Add("bilingual_quantity_mismatch");

        // 3. Cross-language negation / polarity mismatch (e.g. TR rejected / EN approved)
        bool trNeg = HasNegation(text.Tr, isTurkish: true);
        bool enNeg = HasNegation(text.En, isTurkish: false);
        if (trNeg != enNeg)
            conflicts.Add("bilingual_polarity_mismatch");

        // 4. Source-vs-claim polarity inversion (e.g. source says "not add" / "eklememe" while BOTH TR and EN say "add" / "ekleme").
        //    Only flag when ALL supporting citations for the claim carry explicit negation (avoiding multi-paragraph
        //    summary noise) AND neither localized text expresses negation or lexical avoidance/prevention.
        if (checkSourcePolarity && citations.Count > 0)
        {
            bool allCitationsNegated = citations.All(c =>
                HasNegation(c.Quote, isTurkish: false) || HasNegation(c.Quote, isTurkish: true));
            bool hasLexicalAvoidance = EnglishLexicalAvoidanceRegex.IsMatch(text.En)
                || TurkishLexicalAvoidanceRegex.IsMatch(text.Tr);
            if (allCitationsNegated && !trNeg && !enNeg && !hasLexicalAvoidance)
                conflicts.Add("source_polarity_conflict");
        }

        return conflicts;
    }

    private static bool HasWeekdayConflict(LocalizedText text)
    {
        var trDays = TurkishWeekdays.Matches(text.Tr)
            .Select(match => Array.IndexOf(TurkishDayNames, match.Value.ToLower(TurkishCulture).Replace("sali", "salı")))
            .Where(day => day >= 0)
            .ToHashSet();
        var enDays = EnglishWeekdays.Matches(text.En)
            .Select(match => (int)Enum.Parse<DayOfWeek>(match.Value, ignoreCase: true))
            .ToHashSet();
        return trDays.Count > 0 && enDays.Count > 0 && !trDays.SetEquals(enDays);
    }

    private static HashSet<decimal> ExtractNormalizedNumbers(string text, bool isTurkish)
    {
        var nums = new HashSet<decimal>();
        foreach (Match m in DigitNumberRegex.Matches(text))
        {
            var normalized = m.Value.Replace(',', '.');
            if (decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                nums.Add(d);
        }

        var dict = isTurkish ? TurkishNumberWords : EnglishNumberWords;
        var words = WordTokenRegex.Matches(text).Select(m => m.Value).ToArray();
        for (int i = 0; i < words.Length; i++)
        {
            // Ignore Turkish indefinite article "bir" unless followed by a unit/time word
            if (isTurkish && words[i].Equals("bir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= words.Length || !IsUnitWord(words[i + 1]))
                    continue;
            }
            if (dict.TryGetValue(words[i], out int val))
            {
                // Combine simple compound tens + ones (e.g. "twenty five" or "yirmi beş")
                if (val is >= 20 and <= 90 && i + 1 < words.Length &&
                    dict.TryGetValue(words[i + 1], out int ones) && ones is >= 1 and <= 9)
                {
                    nums.Add(val + ones);
                    i++;
                }
                else
                {
                    nums.Add(val);
                }
            }
        }
        return nums;
    }

    private static bool IsUnitWord(string word) =>
        word.ToLower(TurkishCulture) is "gün" or "hafta" or "ay" or "yıl" or "saat" or "dakika" or "saniye" or "adet" or "kişi" or "yüzde";

    private static bool HasNegation(string text, bool isTurkish) =>
        isTurkish ? TurkishNegationRegex.IsMatch(text) : EnglishNegationRegex.IsMatch(text);

    private static bool HasConsistentText(LocalizedText text)
    {
        if (string.IsNullOrWhiteSpace(text.Tr) || string.IsNullOrWhiteSpace(text.En))
            return false;
        return !HasWeekdayConflict(text);
    }

    public string ComputeInputFingerprint(ReportGenerationRequest request)
    {
        var snapshot = new
        {
            request.MeetingTitle,
            request.MeetingDate,
            request.IsMeetingDateVerified,
            request.TranscriptRunId,
            Speakers = request.ActiveSpeakers.OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new { s.Id, s.DisplayName, s.NeedsReview }),
            Segments = request.ActiveSegments.OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
                .Select(s => new { s.Id, s.SpeakerId, s.SourceMode, s.StartMs, s.EndMs, s.PrimaryLanguage, s.EffectiveText, s.IsRedacted })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)));
    }
}
