using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Analysis;

public sealed record ReportValidationIssue(string Path, string Code, bool IsError = true);
public sealed record StructuredReportValidation(BilingualMeetingReport? Report, IReadOnlyList<ReportValidationIssue> Issues)
{
    public bool IsStructurallyValid => Report is not null;
    public bool IsAcceptable => IsStructurallyValid && !Issues.Any(i => i.IsError);
}

/// <summary>Strict shape and source-reference checks, not proof of semantic or bilingual accuracy.</summary>
public static class StructuredReportValidator
{
    public static StructuredReportValidation Validate(string json, JsonObject schema, ReportGenerationRequest request)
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
            var prepared = TranscriptPreparation.Prepare(request);
            var excluded = prepared.ExcludedSegmentIds.ToHashSet();
            var segments = request.ActiveSegments.Where(s => !excluded.Contains(s.Id)).ToDictionary(s => s.Id);
            var speakers = request.ActiveSpeakers.ToDictionary(s => s.Id, StringComparer.Ordinal);
            int index = 0;
            foreach (var item in report.GetEvidenceItems())
            {
                string path = $"$.evidence_items[{index++}]";
                if (item.Evidence.Count == 0) issues.Add(new(path, "missing_evidence"));
                var restored = new List<EvidenceCitation>();
                foreach (var citation in item.Evidence)
                {
                    if (!segments.TryGetValue(citation.SegmentId, out var segment))
                    { issues.Add(new(path, "invalid_segment_id")); continue; }
                    string? originalQuote = FindOriginalQuote(segment.EffectiveText, citation.Quote);
                    if (originalQuote is null) issues.Add(new(path, "quote_not_in_segment"));
                    else restored.Add(citation with { Quote = originalQuote });
                }
                // Restore only source whitespace so the unchanged downstream exact-quote validator works.
                item.Evidence = restored;
                if (item is SpeakerViewpoint viewpoint &&
                    (viewpoint.SpeakerId is null || !speakers.ContainsKey(viewpoint.SpeakerId) ||
                     !restored.Any(c => segments[c.SegmentId].SpeakerId == viewpoint.SpeakerId)))
                    issues.Add(new(path, "unsupported_viewpoint_speaker"));
                if (item is ReportActionItem action)
                {
                    if (action.AssigneeSpeakerId is null) issues.Add(new(path, "unspecified_assignee", false));
                    else if (!speakers.TryGetValue(action.AssigneeSpeakerId, out var speaker) ||
                        !restored.Any(c => segments[c.SegmentId].SpeakerId == speaker.Id ||
                            (!string.IsNullOrWhiteSpace(speaker.DisplayName) && c.Quote.Contains(speaker.DisplayName, StringComparison.OrdinalIgnoreCase))))
                        issues.Add(new(path, "unsupported_assignee"));
                    if (action.DueDateText is null) issues.Add(new(path, "unspecified_deadline", false));
                    else
                    {
                        var sourceDeadline = restored.Select(c => FindOriginalQuote(c.Quote, action.DueDateText)).FirstOrDefault(q => q is not null);
                        if (sourceDeadline is null) issues.Add(new(path, "unsupported_deadline"));
                        else action.DueDateText = sourceDeadline;
                    }
                }
            }
            return new(report, issues);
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

    // Validates the subset used by the existing strict schema, including duplicate/extra fields.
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
