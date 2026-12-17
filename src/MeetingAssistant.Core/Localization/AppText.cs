using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeetingAssistant.Core.Localization;

/// <summary>Local presentation text only. Never changes persisted speech, identifiers or report content.</summary>
public static class AppText
{
    public const string DefaultLanguage = "tr-TR";
    private static readonly IReadOnlyDictionary<string, string> Turkish = Read("tr-TR");
    private static readonly IReadOnlyDictionary<string, string> English = Read("en-US");
    private static string _language = DefaultLanguage;
    private static readonly ConcurrentDictionary<string, Regex> MessagePatterns = new();
    public static string Language => Volatile.Read(ref _language);
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Language);
    public static string Normalize(string? language) => language is "en-US" ? "en-US" : DefaultLanguage;
    public static void SetLanguage(string? language) => Volatile.Write(ref _language, Normalize(language));
    public static IReadOnlyDictionary<string, string> Catalog(string language) => language == "en-US" ? English : Turkish;
    public static string Get(string key) => Get(key, Language);
    public static string Get(string key, string language) => Catalog(language).TryGetValue(key, out var value)
        ? value : throw new KeyNotFoundException($"Missing localization resource: {key}");
    public static string Format(string key, params object?[] args)
    {
        var selected = Language;
        return FormatFor(selected, key, args);
    }
    public static string FormatFor(string language, string key, params object?[] args) =>
        string.Format(CultureInfo.GetCultureInfo(Normalize(language)), Get(key, language), args);
    public static string Channel(Models.AudioChannelKind channel) => Get("Channel" + channel);

    // Re-localizes application-owned envelopes, including historical persisted errors.
    // Captured arguments (names, titles, API details) are kept verbatim.
    public static string TranslateMessage(string? message)
    {
        if (string.IsNullOrEmpty(message)) return message ?? "";
        // Large external diagnostics are content, not application message envelopes.
        if (message.Length > 8192) return message;
        foreach (var source in new[] { Turkish, English })
        {
            foreach (var pair in source.OrderByDescending(p => Regex.Replace(p.Value, @"\{\d+(?::[^}]+)?\}", "").Length))
            {
                if (!pair.Key.StartsWith("Message", StringComparison.Ordinal) && !pair.Key.StartsWith("Recording.", StringComparison.Ordinal) && !pair.Key.StartsWith("Transcription.", StringComparison.Ordinal) && !pair.Key.StartsWith("Local.", StringComparison.Ordinal) && !pair.Key.StartsWith("Soniox.", StringComparison.Ordinal) && !pair.Key.StartsWith("Job.", StringComparison.Ordinal) && !pair.Key.StartsWith("Review.", StringComparison.Ordinal) && pair.Key is not ("LiveConnectionState" or "LiveConnectionError")) continue;
                if (pair.Value == message) return Get(pair.Key);
                if (!pair.Value.Contains('{')) continue;
                int firstPlaceholder = pair.Value.IndexOf('{');
                if (firstPlaceholder > 0 && !message.StartsWith(pair.Value[..firstPlaceholder], StringComparison.Ordinal)) continue;
                var placeholders = Regex.Matches(pair.Value, @"\{(\d+)(?::[^}]+)?\}");
                if (placeholders.Count == 0) continue;
                if (!Regex.Replace(pair.Value, @"\{\d+(?::[^}]+)?\}", "").Any(char.IsLetter)) continue;
                var pattern = Regex.Escape(pair.Value);
                foreach (Match placeholder in placeholders)
                    pattern = pattern.Replace(Regex.Escape(placeholder.Value), $"(?<p{placeholder.Groups[1].Value}>.*?)", StringComparison.Ordinal);
                Match match;
                try
                {
                    var matcher = MessagePatterns.GetOrAdd(pattern, p => new Regex("\\A" + p + "\\z",
                        RegexOptions.Singleline | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100)));
                    match = matcher.Match(message);
                }
                catch (RegexMatchTimeoutException)
                {
                    // A diagnostic must never interrupt language switching or an active recording.
                    continue;
                }
                if (!match.Success) continue;
                return Regex.Replace(Get(pair.Key), @"\{(\d+)(?::[^}]+)?\}", m =>
                {
                    var index = m.Groups[1].Value;
                    var captured = match.Groups["p" + index].Value;
                    if (index == "0" && pair.Key is "Message040" or "Message041" or "Local.DownloadFailed")
                        return TranslateVocabulary(captured, Turkish.Keys.Where(k =>
                            (k.StartsWith("Local.", StringComparison.Ordinal) || k.StartsWith("Recording.", StringComparison.Ordinal) || k.StartsWith("Transcription.", StringComparison.Ordinal))
                            && !Turkish[k].Contains('{')));
                    if (index == "0" && pair.Key is "Message021" or "Message022" or "Message025" or "Message044" or "LiveConnectionState" or "LiveConnectionError")
                        return TranslateVocabulary(captured, Enum.GetValues<Models.AudioChannelKind>().Select(c => "Channel" + c));
                    if (index == "1" && pair.Key == "LiveConnectionState")
                        return TranslateVocabulary(captured, Enum.GetValues<Models.RealtimeConnectionState>().Select(c => "Connection" + c));
                    return captured;
                });
            }
        }
        return message;
    }

    private static string TranslateVocabulary(string value, IEnumerable<string> keys)
    {
        foreach (var key in keys)
            if (Turkish.GetValueOrDefault(key) == value || English.GetValueOrDefault(key) == value) return Get(key);
        return value;
    }

    private static IReadOnlyDictionary<string, string> Read(string language)
    {
        using var stream = typeof(AppText).Assembly.GetManifestResourceStream($"MeetingAssistant.Localization.{language}.json")
            ?? throw new InvalidOperationException("Missing embedded language catalog.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? throw new InvalidDataException("Invalid language catalog.");
    }
}
