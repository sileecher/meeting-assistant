using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

public sealed class RealtimeSessionOptions
{
    public AudioChannelKind Channel { get; init; } = AudioChannelKind.Single;
    public int SampleRate { get; init; } = 16000;
    public int NumChannels { get; init; } = 1;
    public bool EnableSpeakerDiarization { get; init; } = true;
    public bool EnableLanguageIdentification { get; init; } = true;
    public bool EnableEndpointDetection { get; init; } = true;
    public int MaxEndpointDelayMs { get; init; } = 900;
    public bool EnableTwoWayTranslation { get; init; } = true;
    public string LanguageA { get; init; } = "tr";
    public string LanguageB { get; init; } = "en";
    public StructuredGlossary? Glossary { get; init; }
}

public sealed record RealtimeToken(
    string Text,
    bool IsFinal,
    TranslationTokenStatus TranslationStatus,
    string? Language,
    string? Speaker,
    long? StartMs,
    long? EndMs,
    bool IsEndpoint);

public sealed record RealtimeTokenBatch(
    AudioChannelKind Channel,
    IReadOnlyList<RealtimeToken> Tokens,
    bool Finished);

public interface IRealtimeTranslationProvider : IAsyncDisposable
{
    RealtimeConnectionState ConnectionState { get; }

    event EventHandler<RealtimeTokenBatch>? TokenBatchReceived;
    event EventHandler<RealtimeConnectionState>? ConnectionStateChanged;
    event EventHandler<string>? ErrorOccurred;

    Task ConnectAsync(RealtimeSessionOptions options, CancellationToken ct = default);
    Task SendAudioAsync(ReadOnlyMemory<byte> pcm16kMonoBytes, CancellationToken ct = default);
    Task SendFinalizeAsync(CancellationToken ct = default);
    Task SendKeepAliveAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
}
