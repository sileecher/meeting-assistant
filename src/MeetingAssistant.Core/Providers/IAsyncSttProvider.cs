using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public sealed class AsyncSttOptions
{
    public AudioChannelKind Channel { get; init; } = AudioChannelKind.Single;
    public bool EnableSpeakerDiarization { get; init; } = true;
    public bool EnableLanguageIdentification { get; init; } = true;
    public StructuredGlossary? Glossary { get; init; }
}

public sealed record AsyncSttToken(
    string Text,
    long StartMs,
    long EndMs,
    string? Speaker,
    string? Language,
    double Confidence);

public sealed record AsyncSttJobState(
    string ExternalJobId,
    AsyncSttJobStatus Status,
    string? ErrorMessage);

public sealed record AsyncSttTranscriptResult(
    string ExternalJobId,
    IReadOnlyList<AsyncSttToken> Tokens,
    string? Text = null);

/// <summary>
/// Split async STT adapter contract designed for crash-safe persistence:
/// JobOrchestrator saves externalFileId and externalJobId in SQLite after each step.
/// </summary>
public interface IAsyncSttProvider
{
    string ProviderName { get; }

    /// <summary>Local-only validation before recording non-idempotent request intent.</summary>
    void ValidateConfiguration() { }

    Task<string> UploadAudioAsync(string localAudioPath, CancellationToken ct = default);
    Task<string> StartTranscriptionJobAsync(string externalFileId, AsyncSttOptions options, CancellationToken ct = default);
    Task<AsyncSttJobState> GetJobStatusAsync(string externalJobId, CancellationToken ct = default);
    Task<AsyncSttTranscriptResult> FetchTranscriptAsync(string externalJobId, CancellationToken ct = default);
    Task DeleteRemoteFileAsync(string externalFileId, CancellationToken ct = default);
    Task DeleteRemoteTranscriptionAsync(string externalJobId, CancellationToken ct = default);
}
