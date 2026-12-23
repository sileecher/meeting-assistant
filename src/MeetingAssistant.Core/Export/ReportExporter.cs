using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Export;

public enum ExportLanguageMode
{
    Turkish,
    English,
    Bilingual
}

/// <summary>
/// Exports bilingual meeting reports and verbatim transcripts to clean UTF-8 Markdown or JSON.
/// </summary>
public sealed class ReportExporter
{
    public static bool ShouldWithholdStaleReportForPrivacy(
        BilingualMeetingReport? report,
        IReadOnlyList<TranscriptSegment> segments,
        bool isReportStale)
    {
        if (report is null)
            return false;

        bool anyRedactedRow = segments.Any(s =>
            s.IsRedacted || string.Equals(s.EditedText, "[REDACTED]", StringComparison.Ordinal));
        if (isReportStale && anyRedactedRow)
            return true;

        var redactedIds = segments
            .Where(s => s.IsRedacted || string.Equals(s.EditedText, "[REDACTED]", StringComparison.Ordinal))
            .Select(s => s.Id)
            .ToHashSet();
        if (redactedIds.Count > 0 && report.GetAllCitations().Any(c => redactedIds.Contains(c.SegmentId)))
            return true;

        return false;
    }

    public string BuildMarkdown(
        MeetingRecord meeting,
        BilingualMeetingReport? report,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        ExportLanguageMode languageMode = ExportLanguageMode.Bilingual,
        bool includeTranscript = true,
        bool isReportStale = false,
        bool allowStaleRedactedReport = false)
    {
        var sb = new StringBuilder();
        var speakerMap = speakers.ToDictionary(s => s.Id);
        var segmentsById = segments.ToDictionary(s => s.Id);
        bool withholdReport = !allowStaleRedactedReport && ShouldWithholdStaleReportForPrivacy(report, segments, isReportStale);

        sb.AppendLine($"# {meeting.Title}");
        sb.AppendLine();
        sb.AppendLine($"- **Tarih / Date:** {meeting.MeetingDate:yyyy-MM-dd}");
        sb.AppendLine($"- **Süre / Duration:** {TimeSpan.FromMilliseconds(meeting.DurationMs):hh\\:mm\\:ss}");
        sb.AppendLine($"- **Katılımcılar / Participants:** {string.Join(", ", speakers.Where(s => !s.IsFiltered && s.MergedIntoSpeakerId is null).Select(s => s.DisplayName))}");
        sb.AppendLine();

        if (withholdReport)
        {
            sb.AppendLine(languageMode == ExportLanguageMode.English
                ? "> Prior report and quotes were omitted from export because one or more transcript lines were redacted. Generate a new report after reviewing."
                : "> Bir veya daha fazla konuşma satırı gizlendiği için önceki rapor ve alıntılar dışa aktarımdan çıkarıldı. İnceleme sonrası yeni rapor oluşturun.");
            sb.AppendLine();
        }
        else if (report is not null)
        {
            if (isReportStale)
            {
                sb.AppendLine(languageMode == ExportLanguageMode.English
                    ? "> This draft predates the current transcript or speaker labels."
                    : "> Rapor taslağı önceki transkript veya konuşmacı bilgileriyle oluşturuldu.");
                sb.AppendLine();
            }
            if (languageMode is ExportLanguageMode.Turkish or ExportLanguageMode.Bilingual)
                AppendLocalizedReport(sb, report, segmentsById, includeTranscript, isTurkish: true);

            if (languageMode == ExportLanguageMode.Bilingual)
                sb.AppendLine("---\n");

            if (languageMode is ExportLanguageMode.English or ExportLanguageMode.Bilingual)
                AppendLocalizedReport(sb, report, segmentsById, includeTranscript, isTurkish: false);
        }

        if (!includeTranscript)
            return sb.ToString();

        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine("## Düz Transkript / Verbatim Transcript");
        sb.AppendLine();

        foreach (var seg in segments.OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id))
        {
            var speaker = speakerMap.GetValueOrDefault(seg.SpeakerId);
            var name = speaker?.DisplayName ?? seg.SpeakerId;
            var note = seg.IsExcludedFromReport || speaker?.IsFiltered == true ? " · rapor dışı / excluded" :
                speaker?.NeedsReview == true ? " · konuşmacı incelenecek / speaker review" : string.Empty;
            sb.AppendLine($"- <a id=\"segment-{seg.Id}\"></a>`[{FormatTimestamp(seg.StartMs)}]` **{name}** *({seg.PrimaryLanguage}{note})*: {seg.EffectiveText}");
        }

        return sb.ToString();
    }

    private static void AppendLocalizedReport(
        StringBuilder sb, BilingualMeetingReport report, IReadOnlyDictionary<long, TranscriptSegment> segments,
        bool linkTranscript, bool isTurkish)
    {
        string Pick(LocalizedText t) => isTurkish ? t.Tr : t.En;

        sb.AppendLine(isTurkish
            ? $"## Türkçe Toplantı Raporu — {Pick(report.MeetingTypeLabel)}"
            : $"## English Meeting Report — {Pick(report.MeetingTypeLabel)}");
        sb.AppendLine();
        sb.AppendLine(isTurkish ? "_AI taslağı · Alıntıları kaynak kayıttan kontrol edin._" : "_AI draft · Review quotes against the recording._");
        sb.AppendLine();
        sb.AppendLine($"> {Pick(report.MeetingTypeRationale)}{CitationLinks(report.MeetingTypeEvidence, segments, linkTranscript)}");
        sb.AppendLine();

        sb.AppendLine(isTurkish ? "### Özet" : "### Executive Summary");
        sb.AppendLine($"{Pick(report.ExecutiveSummary)}{CitationLinks(report.ExecutiveSummaryEvidence, segments, linkTranscript)}");
        sb.AppendLine();

        if (report.Topics.Count > 0)
        {
            sb.AppendLine(isTurkish ? "### Konuşulan Başlıklar & Görüşler" : "### Topics & Viewpoints");
            foreach (var topic in report.Topics)
            {
                sb.AppendLine($"#### {Pick(topic.Title)}");
                sb.AppendLine($"{Pick(topic.Summary)}{CitationLinks(topic.Evidence, segments, linkTranscript)}");
                foreach (var vp in topic.Viewpoints)
                {
                    sb.AppendLine($"- **{vp.SpeakerName}:** {Pick(vp.Stance)}{EvidenceNotes(vp, segments, linkTranscript, isTurkish)}");
                }
                sb.AppendLine();
            }
        }

        AppendStatements(isTurkish ? "### Alınan Kararlar" : "### Decisions", report.Decisions);
        AppendStatements(isTurkish ? "### Uzlaşılan Noktalar" : "### Consensus Points", report.ConsensusPoints);
        AppendStatements(isTurkish ? "### Ayrışan Noktalar" : "### Disagreements", report.Disagreements);

        if (report.ActionItems.Count > 0)
        {
            sb.AppendLine(isTurkish ? "### Görevler / Aksiyonlar" : "### Action Items");
            foreach (var act in report.ActionItems)
            {
                var owner = string.IsNullOrWhiteSpace(act.Assignee) ? (isTurkish ? "Belirtilmedi" : "Unassigned") : act.Assignee;
                var due = string.IsNullOrWhiteSpace(act.DueDateText) ? (isTurkish ? "Belirtilmedi" : "No due date") : act.DueDateText;
                var iso = string.IsNullOrWhiteSpace(act.DueDateIso) ? string.Empty : $" ({act.DueDateIso})";
                sb.AppendLine($"- [ ] **{Pick(act.Task)}** — *{owner}* · {due}{iso}{EvidenceNotes(act, segments, linkTranscript, isTurkish)}");
            }
            sb.AppendLine();
        }

        AppendStatements(isTurkish ? "### Açık Sorular" : "### Open Questions", report.OpenQuestions);

        void AppendStatements(string heading, IReadOnlyList<GroundedStatement> items)
        {
            if (items.Count == 0)
                return;
            sb.AppendLine(heading);
            foreach (var item in items)
                sb.AppendLine($"- {Pick(item.Text)}{EvidenceNotes(item, segments, linkTranscript, isTurkish)}");
            sb.AppendLine();
        }
    }

    private static string CitationLinks(IReadOnlyList<EvidenceCitation> evidence, IReadOnlyDictionary<long, TranscriptSegment> segments, bool linkTranscript)
    {
        if (evidence is null || evidence.Count == 0)
            return string.Empty;
        var citations = evidence.Where(reference => segments.ContainsKey(reference.SegmentId))
            .Select(reference =>
            {
                var timestamp = FormatTimestamp(segments[reference.SegmentId].StartMs);
                return linkTranscript ? $"[{timestamp}](#segment-{reference.SegmentId})" : timestamp;
            })
            .Distinct()
            .ToArray();
        return citations.Length == 0 ? string.Empty : $" · {string.Join(", ", citations)}";
    }

    private static string EvidenceNotes(ReportEvidenceItem item, IReadOnlyDictionary<long, TranscriptSegment> segments,
        bool linkTranscript, bool isTurkish)
    {
        var citations = item.Evidence.Where(reference => segments.ContainsKey(reference.SegmentId))
            .Select(reference =>
            {
                var timestamp = FormatTimestamp(segments[reference.SegmentId].StartMs);
                return linkTranscript ? $"[{timestamp}](#segment-{reference.SegmentId})" : timestamp;
            })
            .Distinct()
            .ToArray();
        string references = citations.Length == 0 ? string.Empty : $" · {string.Join(", ", citations)}";
        string review = item.Unverified || citations.Length == 0
            ? (isTurkish ? " *(inceleme gerekli)*" : " *(review required)*")
            : string.Empty;
        return references + review;
    }

    public static string FormatTimestamp(long milliseconds) =>
        TimeSpan.FromMilliseconds(milliseconds).ToString(@"hh\:mm\:ss");

    public const string JsonExportSchemaVersion = "meeting-export-v1";

    private static readonly JsonSerializerOptions StructuredJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string BuildJson(
        MeetingRecord meeting,
        BilingualMeetingReport? report,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        bool isReportStale = false,
        MeetingReportRecord? reportMetadata = null,
        bool includeExcludedSegments = true,
        bool allowStaleRedactedReport = false)
    {
        bool withholdReport = !allowStaleRedactedReport && ShouldWithholdStaleReportForPrivacy(report, segments, isReportStale);
        var exportedReport = withholdReport || report is null ? null : JsonSerializer.SerializeToNode(report)?.AsObject();
        // Pending identity suggestions belong to the private review UI only.
        exportedReport?.Remove("speaker_name_suggestions");
        var speakerMap = speakers.ToDictionary(s => s.Id);
        var orderedSegments = segments
            .Where(s => includeExcludedSegments || !s.IsExcludedFromReport)
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.SeqNo)
            .ThenBy(s => s.Id)
            .Select(s => new
            {
                id = s.Id,
                seqNo = s.SeqNo,
                speakerId = s.SpeakerId,
                speakerName = speakerMap.GetValueOrDefault(s.SpeakerId)?.DisplayName ?? s.SpeakerId,
                startMs = s.StartMs,
                endMs = s.EndMs,
                timestamp = FormatTimestamp(s.StartMs),
                language = s.PrimaryLanguage,
                isFiller = s.IsFiller,
                excludedFromReport = s.IsExcludedFromReport,
                text = s.EffectiveText
            })
            .ToArray();

        var bundle = new
        {
            schemaVersion = JsonExportSchemaVersion,
            exportedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            meeting = new
            {
                id = meeting.Id,
                title = meeting.Title,
                meetingDate = meeting.MeetingDate.ToString("yyyy-MM-dd"),
                durationMs = meeting.DurationMs,
                status = meeting.Status.ToString(),
                preferredLanguage = meeting.PreferredLanguage,
                captureMode = meeting.CaptureMode.ToString()
            },
            speakers = speakers.Select(sp => new
            {
                id = sp.Id,
                displayName = sp.DisplayName,
                sourceChannel = sp.SourceChannel.ToString(),
                totalDurationMs = sp.TotalDurationMs,
                segmentCount = sp.SegmentCount,
                needsReview = sp.NeedsReview,
                isFiltered = sp.IsFiltered
            }).ToArray(),
            transcript = orderedSegments,
            report = exportedReport,
            reportStale = isReportStale,
            priorReportOmittedDueToRedaction = withholdReport,
            analysisMetadata = reportMetadata is null ? null : new
            {
                version = reportMetadata.Version,
                modelName = reportMetadata.ModelName,
                analysisIdentity = reportMetadata.AnalysisIdentity,
                inputTokens = reportMetadata.InputTokens,
                outputTokens = reportMetadata.OutputTokens,
                totalTokens = reportMetadata.TotalTokens,
                cachedInputTokens = reportMetadata.CachedInputTokens,
                estimatedCostAmount = reportMetadata.EstimatedCostAmount,
                estimatedCostCurrency = reportMetadata.EstimatedCostCurrency,
                estimatedCostBasis = reportMetadata.EstimatedCostBasis,
                createdAtUtc = reportMetadata.CreatedAt.ToString("O")
            }
        };
        return JsonSerializer.Serialize(bundle, StructuredJsonOptions);
    }

    public static string BuildSafeFileName(string title, DateOnly meetingDate, string extension)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var clean = new string((title ?? string.Empty).Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('_', ' ', '.');
        if (string.IsNullOrWhiteSpace(clean)) clean = "meeting";
        if (clean.Length > 64) clean = clean[..64].TrimEnd('_', ' ', '.');
        return $"{meetingDate:yyyy-MM-dd}_{clean}{ext}";
    }

    public static async Task WriteUtf8FileAsync(string path, string content, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
    }
}
