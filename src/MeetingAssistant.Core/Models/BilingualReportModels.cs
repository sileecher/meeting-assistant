using System.Text.Json.Serialization;

namespace MeetingAssistant.Core.Models;

public sealed class LocalizedText
{
    [JsonPropertyName("tr")]
    public string Tr { get; set; } = string.Empty;

    [JsonPropertyName("en")]
    public string En { get; set; } = string.Empty;
}

public sealed record EvidenceCitation(
    [property: JsonPropertyName("segment_id")] long SegmentId,
    [property: JsonPropertyName("quote")] string Quote);

public sealed record ReportReviewNotice(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("quote")] string? Quote = null,
    [property: JsonPropertyName("is_blocking")] bool IsBlocking = false);

public abstract class ReportEvidenceItem
{
    [JsonPropertyName("evidence")]
    public List<EvidenceCitation> Evidence { get; set; } = new();

    [JsonPropertyName("evidence_segment_ids")]
    public List<long> EvidenceSegmentIds { get; set; } = new();

    [JsonPropertyName("unverified")]
    public bool Unverified { get; set; }

    [JsonPropertyName("review_notices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ReportReviewNotice>? ReviewNotices { get; set; }
}

public sealed class SpeakerViewpoint : ReportEvidenceItem
{
    [JsonPropertyName("speaker_id")]
    public string? SpeakerId { get; set; }

    [JsonPropertyName("speaker_name")]
    public string SpeakerName { get; set; } = string.Empty;

    [JsonPropertyName("stance")]
    public LocalizedText Stance { get; set; } = new();
}

public sealed class ReportTopic
{
    [JsonPropertyName("title")]
    public LocalizedText Title { get; set; } = new();

    [JsonPropertyName("summary")]
    public LocalizedText Summary { get; set; } = new();

    [JsonPropertyName("evidence")]
    public List<EvidenceCitation> Evidence { get; set; } = new();

    [JsonPropertyName("viewpoints")]
    public List<SpeakerViewpoint> Viewpoints { get; set; } = new();

    [JsonPropertyName("unverified")]
    public bool Unverified { get; set; }
}

public sealed class GroundedStatement : ReportEvidenceItem
{
    [JsonPropertyName("text")]
    public LocalizedText Text { get; set; } = new();
}

public sealed class ReportActionItem : ReportEvidenceItem
{
    [JsonPropertyName("task")]
    public LocalizedText Task { get; set; } = new();

    [JsonPropertyName("assignee")]
    public string? Assignee { get; set; }

    [JsonPropertyName("assignee_speaker_id")]
    public string? AssigneeSpeakerId { get; set; }

    [JsonPropertyName("due_date_text")]
    public string? DueDateText { get; set; }

    [JsonPropertyName("due_date_iso")]
    public string? DueDateIso { get; set; }
}

public sealed record SpeakerNameSuggestion(
    [property: JsonPropertyName("segment_id")] long SegmentId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("quote")] string Quote);

public sealed class BilingualMeetingReport
{
    [JsonPropertyName("speaker_name_suggestions")]
    public List<SpeakerNameSuggestion> SpeakerNameSuggestions { get; set; } = [];

    [JsonPropertyName("meeting_type")]
    public MeetingTypeKind MeetingType { get; set; } = MeetingTypeKind.Other;

    [JsonPropertyName("meeting_type_label")]
    public LocalizedText MeetingTypeLabel { get; set; } = new();

    [JsonPropertyName("meeting_type_rationale")]
    public LocalizedText MeetingTypeRationale { get; set; } = new();

    [JsonPropertyName("meeting_type_evidence")]
    public List<EvidenceCitation> MeetingTypeEvidence { get; set; } = new();

    [JsonPropertyName("executive_summary")]
    public LocalizedText ExecutiveSummary { get; set; } = new();

    [JsonPropertyName("executive_summary_evidence")]
    public List<EvidenceCitation> ExecutiveSummaryEvidence { get; set; } = new();

    [JsonPropertyName("topics")]
    public List<ReportTopic> Topics { get; set; } = new();

    [JsonPropertyName("decisions")]
    public List<GroundedStatement> Decisions { get; set; } = new();

    [JsonPropertyName("consensus_points")]
    public List<GroundedStatement> ConsensusPoints { get; set; } = new();

    [JsonPropertyName("disagreements")]
    public List<GroundedStatement> Disagreements { get; set; } = new();

    [JsonPropertyName("action_items")]
    public List<ReportActionItem> ActionItems { get; set; } = new();

    [JsonPropertyName("open_questions")]
    public List<GroundedStatement> OpenQuestions { get; set; } = new();

    [JsonPropertyName("transcript_run_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TranscriptRunId { get; set; }

    [JsonPropertyName("was_masked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WasMasked { get; set; }

    [JsonPropertyName("review_notices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ReportReviewNotice>? ReviewNotices { get; set; }

    public IEnumerable<ReportEvidenceItem> GetEvidenceItems() =>
        Topics.SelectMany(t => t.Viewpoints).Cast<ReportEvidenceItem>()
            .Concat(Decisions)
            .Concat(ConsensusPoints)
            .Concat(Disagreements)
            .Concat(ActionItems)
            .Concat(OpenQuestions);

    public IEnumerable<EvidenceCitation> GetAllCitations() =>
        MeetingTypeEvidence
            .Concat(ExecutiveSummaryEvidence)
            .Concat(Topics.SelectMany(t => t.Evidence))
            .Concat(GetEvidenceItems().SelectMany(i => i.Evidence));
}
