using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;

namespace MeetingAssistant.Core.Providers;

public enum SonioxAsyncErrorKind
{
    None,
    OfflineBlocked,
    MissingConsent,
    ConsentMismatch,
    MissingApiKey,
    DurationLimitExceeded,
    InvalidAudio,
    Unauthorized,
    InsufficientBalance,
    RateLimited,
    TransientServer,
    Timeout,
    AmbiguousRemoteState,
    RemoteJobError,
    CancelledLocally,
    InvalidPayload
}

public sealed class SonioxAsyncException : Exception
{
    public SonioxAsyncErrorKind ErrorKind { get; }
    public int? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }

    public SonioxAsyncException(
        SonioxAsyncErrorKind errorKind,
        string message,
        int? statusCode = null,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorKind = errorKind;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }
}

public sealed record SonioxAudioTrackInput(
    AudioChannelKind Channel,
    string LocalAudioPath,
    long DurationMs,
    string AudioSha256);

public sealed record SonioxConsentSummary(
    string MeetingId,
    string RecipientEndpoint,
    string Model,
    IReadOnlyList<AudioChannelKind> Channels,
    long TotalBillableDurationMs,
    IReadOnlyList<string> LanguageHints,
    IReadOnlyList<string> ContextTerms,
    string ScopeSummary,
    string RetentionAndDeletionNotice,
    string IrreversibleAudioNotice,
    string ConsentFingerprint);

public sealed record SonioxConsentApproval(
    string MeetingId,
    string ConsentFingerprint,
    DateTimeOffset ApprovedAtUtc,
    string Model,
    IReadOnlyList<string> LanguageHints,
    IReadOnlyList<string> ContextTerms,
    bool AllowDuplicateChargeRetry = false);

public sealed record SonioxAsyncRunOptions(
    SonioxConsentApproval Consent,
    string? RunId = null,
    int MaxPollAttempts = 120,
    TimeSpan? InitialPollDelay = null,
    TimeSpan? MaxPollDelay = null);

public sealed record SonioxRemoteTranscriptionStatus(
    string Id,
    string Status,
    string? ErrorMessage = null);

public sealed record SonioxRemoteTranscriptPayload(
    string TranscriptionId,
    IReadOnlyList<AsyncSttToken> Tokens,
    string? FullText = null);

public sealed record SonioxCleanupOutcome(
    bool TranscriptionDeleted,
    bool FileDeleted,
    RemoteCleanupState CleanupState,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record SonioxAsyncRunResult(
    bool Succeeded,
    SonioxAsyncErrorKind ErrorKind,
    string? ErrorMessage,
    IReadOnlyList<RemoteJobRecord> Jobs,
    IReadOnlyList<ChannelTokenStream> Streams,
    int CleanupPendingCount,
    bool RequiresReconciliation);

public static class SonioxConsentBuilder
{
    public const long MaxSingleFileDurationMs = 300L * 60L * 1000L; // 300 minutes per Soniox docs

    public static IReadOnlyList<SonioxAudioTrackInput> BuildAudioInputs(
        IReadOnlyList<RecordedTrackMetadata> tracks, long meetingDurationMs)
    {
        var result = new List<SonioxAudioTrackInput>();
        foreach (var track in tracks.OrderBy(t => t.Channel))
        {
            var path = !string.IsNullOrWhiteSpace(track.EncodedM4aPath) && File.Exists(track.EncodedM4aPath)
                ? track.EncodedM4aPath!
                : track.PcmPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            long durMs = track.SampleRate > 0 && track.TotalSamplesWritten > 0
                ? track.TotalSamplesWritten * 1000L / track.SampleRate
                : meetingDurationMs;
            var hash = TranscriptVersionService.ComputeAudioSha256(path);
            result.Add(new SonioxAudioTrackInput(track.Channel, path, durMs, hash));
        }
        return result;
    }

    public static IReadOnlyList<string> ResolveLanguageHints(string? languageSelection) =>
        (languageSelection ?? "auto").Trim().ToLowerInvariant() switch
        {
            "tr" => new[] { "tr" },
            "en" => new[] { "en" },
            "mixed" or "tr+en" or "tr,en" => new[] { "tr", "en" },
            _ => Array.Empty<string>() // Auto: omit language_hints
        };

    public static string ComputeConsentFingerprint(
        string meetingId,
        IReadOnlyList<SonioxAudioTrackInput> tracks,
        string model,
        IReadOnlyList<string> languageHints,
        IReadOnlyList<string> contextTerms)
    {
        var canonical = new
        {
            meetingId,
            model = model.Trim(),
            tracks = tracks.OrderBy(t => t.Channel)
                .Select(t => new { channel = t.Channel.ToString(), t.AudioSha256, t.DurationMs })
                .ToArray(),
            languageHints = languageHints.Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct().OrderBy(h => h, StringComparer.Ordinal).ToArray(),
            contextTerms = contextTerms.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical)))).ToLowerInvariant();
    }

    public static SonioxConsentSummary BuildSummary(
        string meetingId,
        string endpoint,
        string model,
        IReadOnlyList<SonioxAudioTrackInput> tracks,
        IReadOnlyList<string> languageHints,
        IReadOnlyList<string> contextTerms)
    {
        var cleanHints = languageHints.Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct().ToArray();
        var cleanTerms = contextTerms.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var totalBillable = tracks.Sum(t => Math.Max(0, t.DurationMs));
        var fingerprint = ComputeConsentFingerprint(meetingId, tracks, model, cleanHints, cleanTerms);

        var scope = tracks.Count > 1
            ? AppText.Format("Soniox.ScopeDualChannels", tracks.Count, TimeSpan.FromMilliseconds(totalBillable).ToString(@"hh\:mm\:ss"))
            : AppText.Format("Soniox.ScopeSingleChannel", TimeSpan.FromMilliseconds(totalBillable).ToString(@"hh\:mm\:ss"));

        return new SonioxConsentSummary(
            MeetingId: meetingId,
            RecipientEndpoint: endpoint,
            Model: model,
            Channels: tracks.Select(t => t.Channel).ToArray(),
            TotalBillableDurationMs: totalBillable,
            LanguageHints: cleanHints,
            ContextTerms: cleanTerms,
            ScopeSummary: scope,
            RetentionAndDeletionNotice: AppText.Get("Soniox.RetentionNotice"),
            IrreversibleAudioNotice: AppText.Get("Soniox.IrreversibleWarning"),
            ConsentFingerprint: fingerprint);
    }
}
