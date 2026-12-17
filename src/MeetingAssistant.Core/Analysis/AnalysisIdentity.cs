using System.Security.Cryptography;
using System.Text.Json;

namespace MeetingAssistant.Core.Analysis;

public sealed record AnalysisConfiguration(
    string Model,
    string Endpoint,
    string PromptVersion,
    string SchemaVersion,
    IReadOnlyList<string> Languages,
    int OutputLimit,
    IReadOnlyDictionary<string, string>? GenerationSettings = null);

public static class AnalysisIdentity
{
    public static string Compute(
        PreparedTranscript transcript,
        AnalysisConfiguration configuration,
        IEnumerable<long>? excludedSegmentIds = null,
        string? prompt = null,
        string? schema = null)
    {
        if (string.IsNullOrWhiteSpace(configuration.Model) || string.IsNullOrWhiteSpace(configuration.PromptVersion) ||
            string.IsNullOrWhiteSpace(configuration.SchemaVersion) || configuration.Languages.Count == 0 || configuration.OutputLimit <= 0)
            throw new ArgumentException("Analysis configuration is incomplete.");

        var canonical = new
        {
            identity_version = "analysis-sha256-v2",
            preparation_version = TranscriptPreparation.Version,
            transcript_run_id = transcript.TranscriptRunId,
            was_masked = transcript.WasMasked,
            masking_fingerprint = transcript.MaskingFingerprint,
            transcript.Json,
            excluded = transcript.ExcludedSegmentIds.Concat(excludedSegmentIds ?? []).Distinct().Order(),
            configuration.Model,
            Endpoint = configuration.Endpoint.TrimEnd('/'),
            configuration.PromptVersion,
            configuration.SchemaVersion,
            languages = configuration.Languages.Select(l => l.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal),
            configuration.OutputLimit,
            settings = (configuration.GenerationSettings ?? new Dictionary<string, string>()).OrderBy(s => s.Key, StringComparer.Ordinal),
            prompt,
            schema
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
    }
}
