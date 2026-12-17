using System.Text.RegularExpressions;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Pipeline;

/// <summary>
/// Single normalization point for raw speaker labels, legacy double-prefixed values,
/// unknown speaker detection, and localized display labels.
/// </summary>
public static class SpeakerLabelNormalizer
{
    public const string UnknownRawLabel = "speaker_unknown";
    public const string LocalUserRawLabel = "local_user";

    private static readonly Regex TrailingDigitsRegex = new(@"(\d+)$", RegexOptions.Compiled);

    /// <summary>
    /// Returns true if the label represents an unknown/unattributed speaker,
    /// including empty values, "unknown", "speaker_unknown", and legacy "speaker_speaker_unknown".
    /// </summary>
    public static bool IsUnknownLabel(string? rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel))
            return true;

        var stripped = StripRepeatedSpeakerPrefixes(rawLabel.Trim());
        return stripped.Length == 0
            || stripped.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("none", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("unassigned", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if the label represents a user-created manual speaker identity.
    /// </summary>
    public static bool IsManualLabel(string? rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel))
            return false;

        var stripped = StripRepeatedSpeakerPrefixes(rawLabel.Trim());
        return stripped.StartsWith("manual_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Produces a single canonical raw speaker label without double-prefixing.
    /// </summary>
    public static string NormalizeRawLabel(string? rawLabel, bool isSingleLocalUser = false)
    {
        if (isSingleLocalUser)
            return LocalUserRawLabel;

        if (IsUnknownLabel(rawLabel))
            return UnknownRawLabel;

        var trimmed = rawLabel!.Trim();
        if (trimmed.Equals(LocalUserRawLabel, StringComparison.OrdinalIgnoreCase))
            return LocalUserRawLabel;

        var stripped = StripRepeatedSpeakerPrefixes(trimmed);
        if (stripped.Length == 0 || stripped.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return UnknownRawLabel;

        if (stripped.StartsWith("manual_", StringComparison.OrdinalIgnoreCase))
            return stripped;

        if (stripped.StartsWith("diar_", StringComparison.OrdinalIgnoreCase) ||
            stripped.StartsWith("soniox_", StringComparison.OrdinalIgnoreCase))
            return stripped;

        return $"speaker_{stripped}";
    }

    /// <summary>
    /// Returns a clean localized display name for an automatic speaker label.
    /// Never exposes raw technical prefixes such as "diar_remote_1" or "speaker_speaker_unknown".
    /// </summary>
    public static string BuildDisplayName(
        string? rawLabel,
        AudioChannelKind channel,
        int fallbackOrdinal,
        bool isSingleLocalUser,
        string localUserDisplayName,
        string? language = null)
    {
        var lang = string.IsNullOrWhiteSpace(language) ? AppText.Language : AppText.Normalize(language);

        if (isSingleLocalUser)
            return string.IsNullOrWhiteSpace(localUserDisplayName) ? "Ben" : localUserDisplayName.Trim();

        var normalized = NormalizeRawLabel(rawLabel);
        if (IsUnknownLabel(normalized))
            return AppText.Get("Message055", lang);

        var ordinalText = ExtractFriendlyOrdinal(normalized, fallbackOrdinal);
        return channel == AudioChannelKind.RemoteLoopback
            ? AppText.FormatFor(lang, "Message056", ordinalText)
            : AppText.FormatFor(lang, "Message057", ordinalText);
    }

    /// <summary>
    /// Normalizes a legacy persisted display name if it contains raw technical identifiers
    /// (for example "Konuşmacı speaker_unknown" or "Katılımcı diar_remote_1").
    /// Preserves user-chosen display names untouched.
    /// </summary>
    public static string NormalizeLegacyDisplayName(
        string? displayName,
        string? rawLabel,
        AudioChannelKind channel,
        int fallbackOrdinal,
        string? language = null)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return BuildDisplayName(rawLabel, channel, fallbackOrdinal, false, string.Empty, language);

        var trimmed = displayName.Trim();
        if (trimmed.Contains("speaker_unknown", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("speaker_speaker_", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("diar_", StringComparison.OrdinalIgnoreCase))
        {
            return BuildDisplayName(rawLabel, channel, fallbackOrdinal, false, string.Empty, language);
        }

        return trimmed;
    }

    private static string ExtractFriendlyOrdinal(string normalizedRawLabel, int fallbackOrdinal)
    {
        var match = TrailingDigitsRegex.Match(normalizedRawLabel);
        if (match.Success && int.TryParse(match.Groups[1].Value, out int parsed) && parsed > 0)
            return parsed.ToString();

        return Math.Max(1, fallbackOrdinal).ToString();
    }

    private static string StripRepeatedSpeakerPrefixes(string value)
    {
        var current = value;
        while (current.StartsWith("speaker_", StringComparison.OrdinalIgnoreCase))
            current = current["speaker_".Length..];
        return current;
    }
}
