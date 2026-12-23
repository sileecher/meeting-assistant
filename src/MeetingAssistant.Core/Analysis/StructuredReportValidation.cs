using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Analysis;

public sealed record ReportValidationIssue(string Path, string Code, bool IsError = true, string? Quote = null);

public sealed record StructuredReportValidation(BilingualMeetingReport? Report, IReadOnlyList<ReportValidationIssue> Issues)
{
    public bool IsStructurallyValid => Report is not null;
    public bool IsAcceptable => IsStructurallyValid && !Issues.Any(i => i.IsError);
}

/// <summary>
/// Two-stage structured report validator:
/// Stage 1 checks strict schema shape, required evidence arrays, segment membership, exact quote containment
/// (against masked prepared text when masked), speaker attribution certainty, irrelevant/non-speech quotes,
/// conditional/tentative offers masquerading as definite commitments, and unsupported deadlines.
/// Stage 2 flags cross-language conflicts (weekdays, quantities/units, polarity), source-vs-claim polarity
/// inversions, and resolved questions in open_questions with honest review notices.
/// </summary>
public static class StructuredReportValidator
{
    private static readonly Regex GreetingOrFillerQuoteRegex = new(
        @"^\s*(?:hello|hi|hey|good\s+(?:morning|afternoon|evening)|welcome|thanks|thank\s+you|okay|ok|merhaba|selam|günaydın|iyi\s+(?:günler|akşamlar)|hoş\s+geldiniz|teşekkürler|sağ\s+ol|tamam)(?:\s+(?:everyone|everybody|all|folks|team|arkadaşlar|herkese|ekip))?[\s\p{P}]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ConditionalOrTentativeRegex = new(
        @"\b(?:if\s+needed|if\s+you\s+(?:want|need|'d\s+like)|can\s+help\s+if|could\s+help\s+if|maybe|might|perhaps|i\s+guess|not\s+sure\s+if|possibly|gerekirse|isterseniz|ihtiyaç\s+olursa|yardımcı\s+olabilirim|belki|sanırım|galiba|olabilir)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ExplicitCommitmentRegex = new(
        @"\b(?:i\s+will|i'll|we\s+will|we'll|going\s+to|assigned\s+to|will\s+(?:send|prepare|look|check|handle|create|update|share|deliver|follow|fix|write|research)|göndereceğim|hazırlayacağım|araştıracağım|bakacağım|yapacağım|paylaşacağım|üstleniyorum|hallederim|tamamlayacağım)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BareQuantityWithoutDateRegex = new(
        @"^\s*\d+\s*(?:work\s+orders?|orders?|items?|users?|tickets?|minutes?|seconds?|hours?|mb|gb|%|iş\s+emri|adet|kişi|dakika|saniye|saat)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DateLikeCueRegex = new(
        @"\b(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday|pazartesi|sal[ıi]|çarşamba|perşembe|cuma|cumartesi|pazar|today|tomorrow|next\s+week|this\s+week|end\s+of|eod|eow|q[1-4]|jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec|ocak|şubat|mart|nisan|mayıs|haziran|temmuz|ağustos|eylül|ekim|kasım|aralık|bugün|yarın|gelecek\s+hafta|bu\s+hafta|haftaya|ayın|\d{4}-\d{2}-\d{2}|\d{1,2}\.\d{1,2}\.\d{4}|\d{1,2}/\d{1,2})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex InlineAnsweredQuestionRegex = new(
        @"\?\s*(?:yes|yeah|yep|no|nope|correct|right|sure|exactly|already|it\s+is|we\s+do|they\s+do|evet|hayır|doğru|kesinlikle|zaten|destekliyor|çalışıyor|var|yok)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DirectNextTurnAnswerStartRegex = new(
        @"^\s*(?:yes|yeah|yep|well\b|no\b|nope|sure|right|correct|exactly|actually|because|it's|it\s+is|i\s+might\s+be\s+able|i\s+talked\s+to|i've\s+heard|evet|hayır|doğru|kesinlikle|aslında|çünkü|zaten|tabii)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ContentWordRegex = new(
        @"\b[\p{L}]{4,}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> QuestionStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "whats", "when", "where", "which", "whose", "whom", "does", "have", "that", "this",
        "with", "from", "about", "there", "their", "they", "were", "been", "would", "could", "should",
        "going", "anyone", "idea", "much", "like", "think", "know", "nasıl", "neden", "niçin", "hangi",
        "bunun", "şunun", "onun", "için", "olan", "oldu", "olur", "var", "miydi", "mıydı"
    };

    public static StructuredReportValidation Validate(
        string json,
        JsonObject schema,
        ReportGenerationRequest request,
        PreparedTranscript? precomputedView = null)
    {
        var issues = new List<ReportValidationIssue>();
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return new(null, [new("$", "malformed_json")]); }

        using (document)
        {
            Check(document.RootElement, schema, "$", issues);
            if (issues.Count > 0) return new(null, issues);

            var report = JsonSerializer.Deserialize<BilingualMeetingReport>(json)!;
            var prepared = precomputedView ?? TranscriptPreparation.Prepare(request);
            var excluded = prepared.ExcludedSegmentIds.ToHashSet();
            var orderedSegments = request.ActiveSegments
                .Where(s => !excluded.Contains(s.Id))
                .OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
                .ToList();
            var segments = orderedSegments.ToDictionary(s => s.Id);
            report.SpeakerNameSuggestions = SpeakerNameReview.Validate(report.SpeakerNameSuggestions, segments, prepared);
            var speakers = request.ActiveSpeakers.ToDictionary(s => s.Id, StringComparer.Ordinal);

            report.TranscriptRunId = prepared.TranscriptRunId;
            report.WasMasked = prepared.WasMasked;

            // Validate top-level evidence arrays (v2 schema: meeting_type_evidence, executive_summary_evidence)
            report.MeetingTypeEvidence = ValidateEvidenceList(
                report.MeetingTypeEvidence, "$.meeting_type_evidence", segments, prepared, issues, requireSubstantive: true);
            report.ExecutiveSummaryEvidence = ValidateEvidenceList(
                report.ExecutiveSummaryEvidence, "$.executive_summary_evidence", segments, prepared, issues, requireSubstantive: true);

            // Apply bilingual & source semantic checks to top-level rationale and executive summary as well!
            CheckBilingualAndSourceSemantics(report.MeetingTypeRationale, report.MeetingTypeEvidence, "$.meeting_type_rationale", issues, null);
            CheckBilingualAndSourceSemantics(report.ExecutiveSummary, report.ExecutiveSummaryEvidence, "$.executive_summary", issues, null);

            // Validate topics[].evidence
            for (int tIdx = 0; tIdx < report.Topics.Count; tIdx++)
            {
                var topic = report.Topics[tIdx];
                string tPath = $"$.topics[{tIdx}]";
                topic.Evidence = ValidateEvidenceList(
                    topic.Evidence, tPath + ".evidence", segments, prepared, issues, requireSubstantive: true);

                // Check bilingual consistency on topic title (heading noun phrase) & bilingual+source semantics on summary
                CheckBilingualAndSourceSemantics(topic.Title, topic.Evidence, tPath + ".title", issues, null, checkSourcePolarity: false);
                CheckBilingualAndSourceSemantics(topic.Summary, topic.Evidence, tPath + ".summary", issues, null);
                if (issues.Any(i => i.Path.StartsWith(tPath, StringComparison.Ordinal)))
                    topic.Unverified = true;
            }

            // Validate all evidence-bearing items
            int index = 0;
            foreach (var item in report.GetEvidenceItems())
            {
                string path = $"$.evidence_items[{index++}]";
                var itemNotices = new List<ReportReviewNotice>();
                var restored = ValidateEvidenceList(item.Evidence, path, segments, prepared, issues, requireSubstantive: true);
                item.Evidence = restored;
                item.EvidenceSegmentIds = restored.Select(c => c.SegmentId).Distinct().ToList();

                if (item is SpeakerViewpoint viewpoint)
                {
                    var resolvedId = viewpoint.SpeakerId is null ? null : prepared.ResolveSpeakerId(viewpoint.SpeakerId);
                    viewpoint.SpeakerId = resolvedId;
                    if (resolvedId is null || !speakers.TryGetValue(resolvedId, out var speaker) ||
                        !restored.Any(c => segments[c.SegmentId].SpeakerId == resolvedId))
                    {
                        issues.Add(new(path, "unsupported_viewpoint_speaker", true));
                    }
                    else
                    {
                        viewpoint.SpeakerName = speaker.DisplayName;
                    }
                    CheckBilingualAndSourceSemantics(viewpoint.Stance, restored, path, issues, itemNotices);
                }
                else if (item is ReportActionItem action)
                {
                    var resolvedAssigneeId = action.AssigneeSpeakerId is null ? null : prepared.ResolveSpeakerId(action.AssigneeSpeakerId);
                    action.AssigneeSpeakerId = resolvedAssigneeId;

                    // Reject actions derived solely from background/non-speech segments
                    if (restored.Count > 0 && restored.All(c =>
                    {
                        var r = segments[c.SegmentId].GetReviewReasons();
                        return r.Contains(SegmentReviewReason.BackgroundCandidate) || r.Contains(SegmentReviewReason.NonSpeech);
                    }))
                    {
                        issues.Add(new(path, "unsupported_background_action", true, restored[0].Quote));
                    }

                    // Block conditional offers / tentative hedges masquerading as definite actions
                    if (restored.Count > 0 && IsTentativeWithoutCommitment(restored))
                    {
                        issues.Add(new(path, "tentative_action_commitment", true, restored[0].Quote));
                        itemNotices.Add(new(path, "tentative_action_commitment", AppText.Get("Report.SemanticCheckRequired"), restored[0].Quote, IsBlocking: true));
                    }

                    if (resolvedAssigneeId is null)
                    {
                        issues.Add(new(path, "unspecified_assignee", false));
                    }
                    else if (!speakers.TryGetValue(resolvedAssigneeId, out var speaker) ||
                        !restored.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id ||
                            (!string.IsNullOrWhiteSpace(speaker.DisplayName) && c.Quote.Contains(speaker.DisplayName, StringComparison.OrdinalIgnoreCase))))
                    {
                        issues.Add(new(path, "unsupported_assignee", true));
                    }
                    else if (IsAttributionUncertain(speaker, restored, segments))
                    {
                        // Do not allow definite owner assignment when speaker/segment attribution is uncertain, mixed, unknown, or flagged for review
                        issues.Add(new(path, "uncertain_assignee", true, restored.FirstOrDefault()?.Quote));
                        action.Assignee = null;
                    }

                    if (action.DueDateText is null)
                    {
                        issues.Add(new(path, "unspecified_deadline", false));
                    }
                    else if (IsNonDeadlineQuantity(action.DueDateText))
                    {
                        issues.Add(new(path, "invalid_deadline_value", true, action.DueDateText));
                    }
                    else
                    {
                        var sourceDeadline = restored.Select(c => FindOriginalQuote(c.Quote, action.DueDateText)).FirstOrDefault(q => q is not null);
                        if (sourceDeadline is null)
                            issues.Add(new(path, "unsupported_deadline", true, action.DueDateText));
                        else
                            action.DueDateText = sourceDeadline;
                    }

                    CheckBilingualAndSourceSemantics(action.Task, restored, path, issues, itemNotices);
                }
                else if (item is GroundedStatement statement)
                {
                    bool isOpenQuestion = report.OpenQuestions.Contains(statement);
                    if (isOpenQuestion && restored.Any(c => IsQuestionResolvedInTranscript(orderedSegments, segments[c.SegmentId], c.Quote)))
                    {
                        issues.Add(new(path, "resolved_question_in_open_questions", false, restored[0].Quote));
                        itemNotices.Add(new(path, "resolved_question_in_open_questions", AppText.Get("Report.SemanticCheckRequired"), restored[0].Quote, IsBlocking: false));
                        statement.Unverified = true;
                    }
                    CheckBilingualAndSourceSemantics(statement.Text, restored, path, issues, itemNotices);
                }

                if (itemNotices.Count > 0)
                {
                    item.ReviewNotices = itemNotices;
                    item.Unverified = true;
                }
            }

            var topNotices = issues
                .Where(i => i.Code is not ("unspecified_assignee" or "unspecified_deadline"))
                .Select(i => new ReportReviewNotice(i.Path, i.Code, AppText.Get("Report.SemanticCheckRequired"), i.Quote, i.IsError))
                .ToList();
            if (topNotices.Count > 0)
                report.ReviewNotices = topNotices;

            return new(report, issues);
        }
    }

    private static List<EvidenceCitation> ValidateEvidenceList(
        IReadOnlyList<EvidenceCitation> citations,
        string path,
        IReadOnlyDictionary<long, TranscriptSegment> segments,
        PreparedTranscript prepared,
        List<ReportValidationIssue> issues,
        bool requireSubstantive)
    {
        if (citations.Count == 0)
        {
            issues.Add(new(path, "missing_evidence", true));
            return new List<EvidenceCitation>();
        }

        var restored = new List<EvidenceCitation>();
        foreach (var citation in citations)
        {
            if (!segments.TryGetValue(citation.SegmentId, out var segment))
            {
                issues.Add(new(path, "invalid_segment_id", true, citation.Quote));
                continue;
            }
            var expectedText = prepared.EffectiveTextBySegmentId is not null &&
                prepared.EffectiveTextBySegmentId.TryGetValue(segment.Id, out var masked)
                ? masked
                : segment.EffectiveText;
            string? originalQuote = FindOriginalQuote(expectedText, citation.Quote);
            if (originalQuote is null)
                issues.Add(new(path, "quote_not_in_segment", true, citation.Quote));
            else
                restored.Add(citation with { Quote = originalQuote });
        }

        if (requireSubstantive && restored.Count > 0 && restored.All(c => IsNonSubstantiveEvidenceQuote(c.Quote)))
        {
            issues.Add(new(path, "irrelevant_evidence", true, restored[0].Quote));
        }

        return restored;
    }

    internal static bool IsNonSubstantiveEvidenceQuote(string? quote)
    {
        if (string.IsNullOrWhiteSpace(quote))
            return true;
        var trimmed = quote.Trim();
        if (TranscriptPostProcessor.IsNonSpeechMarker(trimmed))
            return true;
        if (TranscriptPostProcessor.IsPureFillerText(trimmed))
            return true;
        if (GreetingOrFillerQuoteRegex.IsMatch(trimmed))
            return true;
        return false;
    }

    internal static bool IsTentativeWithoutCommitment(IReadOnlyList<EvidenceCitation> citations)
    {
        bool anyTentative = citations.Any(c => ConditionalOrTentativeRegex.IsMatch(c.Quote));
        if (!anyTentative)
            return false;
        bool anyCommitment = citations.Any(c => ExplicitCommitmentRegex.IsMatch(c.Quote));
        return !anyCommitment;
    }

    internal static bool IsAttributionUncertain(
        SpeakerRecord speaker,
        IReadOnlyList<EvidenceCitation> citations,
        IReadOnlyDictionary<long, TranscriptSegment> segments)
    {
        if (speaker.IsUnknownSpeaker || speaker.NeedsReview)
            return true;
        foreach (var c in citations)
        {
            if (!segments.TryGetValue(c.SegmentId, out var seg))
                continue;
            var reasons = seg.GetReviewReasons();
            if (reasons.Contains(SegmentReviewReason.UnknownSpeaker) ||
                reasons.Contains(SegmentReviewReason.PossibleSpeakerChange) ||
                reasons.Contains(SegmentReviewReason.OverlappingSpeech) ||
                reasons.Contains(SegmentReviewReason.BackgroundCandidate))
                return true;
        }
        return false;
    }

    internal static bool IsNonDeadlineQuantity(string dueDateText)
    {
        var trimmed = dueDateText.Trim();
        if (DateLikeCueRegex.IsMatch(trimmed))
            return false;
        return BareQuantityWithoutDateRegex.IsMatch(trimmed);
    }

    internal static bool IsQuestionResolvedInTranscript(
        IReadOnlyList<TranscriptSegment> orderedSegments,
        TranscriptSegment citedSegment,
        string quote)
    {
        if (IsQuestionResolvedInSegment(citedSegment.EffectiveText, quote))
            return true;

        // Also check immediately following turn(s) when a question at the end of a segment is answered in the next row.
        int idx = -1;
        for (int i = 0; i < orderedSegments.Count; i++)
        {
            if (orderedSegments[i].Id == citedSegment.Id)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0 || idx + 1 >= orderedSegments.Count)
            return false;

        var questionWords = ContentWordRegex.Matches(string.IsNullOrWhiteSpace(quote) ? citedSegment.EffectiveText : quote)
            .Select(m => m.Value.ToLowerInvariant())
            .Where(w => !QuestionStopWords.Contains(w))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nextSeg = orderedSegments[idx + 1];
        long gapMs = nextSeg.StartMs - citedSegment.EndMs;
        if (gapMs <= 5_000 && !string.Equals(nextSeg.SpeakerId, citedSegment.SpeakerId, StringComparison.Ordinal))
        {
            var nextText = nextSeg.EffectiveText.Trim();
            if (nextText.Length >= 3 && !nextText.EndsWith('?'))
            {
                if (DirectNextTurnAnswerStartRegex.IsMatch(nextText))
                    return true;

                if (questionWords.Count > 0 &&
                    ContentWordRegex.Matches(nextText).Any(m => questionWords.Contains(m.Value)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsQuestionResolvedInSegment(string segmentText, string quote)
    {
        if (string.IsNullOrWhiteSpace(segmentText))
            return false;

        // Locate the '?' belonging to the cited quote (rather than stopping at an earlier '?' in multi-question turns).
        int qIdx = -1;
        var trimmedQuote = quote?.Trim() ?? string.Empty;
        if (trimmedQuote.Length > 0)
        {
            int quotePos = segmentText.IndexOf(trimmedQuote, StringComparison.OrdinalIgnoreCase);
            if (quotePos >= 0)
            {
                int localQ = trimmedQuote.LastIndexOf('?');
                if (localQ >= 0)
                    qIdx = quotePos + localQ;
                else
                    qIdx = segmentText.IndexOf('?', quotePos + trimmedQuote.Length);
            }
        }
        if (qIdx < 0)
            qIdx = segmentText.LastIndexOf('?');

        if (qIdx >= 0 && qIdx + 1 < segmentText.Length)
        {
            var after = segmentText[(qIdx + 1)..].Trim();
            if (after.Length >= 2)
            {
                if (InlineAnsweredQuestionRegex.IsMatch("? " + after))
                    return true;

                // Check if any sentence after the cited '?' is a declarative non-question >= 2 words.
                var clauses = Regex.Split(after, @"(?<=[.!?])\s+");
                foreach (var rawClause in clauses)
                {
                    var clause = rawClause.Trim();
                    if (clause.Length >= 3 && !clause.EndsWith('?'))
                    {
                        var words = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (words.Length >= 2)
                            return true;
                    }
                }
            }
        }

        return InlineAnsweredQuestionRegex.IsMatch(segmentText);
    }

    private static void CheckBilingualAndSourceSemantics(
        LocalizedText text,
        IReadOnlyList<EvidenceCitation> citations,
        string path,
        List<ReportValidationIssue> issues,
        List<ReportReviewNotice>? itemNotices,
        bool checkSourcePolarity = true)
    {
        var semanticConflicts = ReportValidator.DetectSemanticConflicts(text, citations, checkSourcePolarity);
        foreach (var code in semanticConflicts)
        {
            var quote = citations.FirstOrDefault()?.Quote;
            issues.Add(new(path, code, IsError: false, Quote: quote));
            itemNotices?.Add(new(path, code, AppText.Get("Report.SemanticCheckRequired"), quote, IsBlocking: false));
        }
    }

    private static string? FindOriginalQuote(string source, string quote)
    {
        if (string.IsNullOrWhiteSpace(quote)) return null;
        if (source.Contains(quote, StringComparison.Ordinal)) return quote;
        var normalized = TranscriptPreparation.Normalize(quote);
        var pattern = string.Join(@"\s+", normalized.Split(' ').Select(Regex.Escape));
        var match = Regex.Match(source, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return match.Success ? match.Value : null;
    }

    // Validates the subset used by the strict JSON schema, including duplicate/extra fields.
    private static void Check(JsonElement value, JsonObject schema, string path, List<ReportValidationIssue> issues)
    {
        var typeNode = schema["type"]!;
        var types = typeNode is JsonArray array ? array.Select(t => t!.GetValue<string>()).ToArray() : [typeNode.GetValue<string>()];
        bool matches = types.Any(type => type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "null" => value.ValueKind == JsonValueKind.Null,
            _ => false
        });
        if (!matches) { issues.Add(new(path, "invalid_type")); return; }
        if (value.ValueKind == JsonValueKind.String)
        {
            if (string.IsNullOrWhiteSpace(value.GetString())) issues.Add(new(path, "empty_value"));
            if (schema["enum"] is JsonArray allowed && !allowed.Any(a => a!.GetValue<string>() == value.GetString()))
                issues.Add(new(path, "unsupported_value"));
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            var properties = schema["properties"]!.AsObject();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) issues.Add(new(path + "." + property.Name, "duplicate_field"));
                if (!properties.TryGetPropertyValue(property.Name, out var child)) issues.Add(new(path + "." + property.Name, "unexpected_field"));
                else Check(property.Value, child!.AsObject(), path + "." + property.Name, issues);
            }
            foreach (var required in schema["required"]!.AsArray())
                if (!names.Contains(required!.GetValue<string>())) issues.Add(new(path + "." + required.GetValue<string>(), "missing_field"));
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var child in value.EnumerateArray()) Check(child, schema["items"]!.AsObject(), $"{path}[{index++}]", issues);
        }
    }
}
