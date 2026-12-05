using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Real-time WebSocket adapter for Soniox stt-rt-v6 (two-way TR <-> EN translation,
/// diarization, endpointing, keepalive and manual finalize). New sessions require explicit connection.
/// </summary>
public sealed class SonioxRealtimeV6Client : IRealtimeTranslationProvider
{
    private const string EndpointTokenMarker = "<end>";
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(12);

    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ILogger<SonioxRealtimeV6Client> _logger;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private WebSocket? _socket;
    private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connectSocket;
    private CancellationTokenSource? _sessionCts;
    private Task? _receiveLoopTask;
    private Task? _keepAliveLoopTask;
    private RealtimeSessionOptions? _currentOptions;
    private DateTimeOffset _lastClientActivityUtc = DateTimeOffset.UtcNow;
    private volatile bool _isUserClosing;
    private int _disposed;
    private int _connected;

    public RealtimeConnectionState ConnectionState { get; private set; } = RealtimeConnectionState.Disconnected;

    public event EventHandler<RealtimeTokenBatch>? TokenBatchReceived;
    public event EventHandler<RealtimeConnectionState>? ConnectionStateChanged;
    public event EventHandler<string>? ErrorOccurred;

    public SonioxRealtimeV6Client(
        AppSettings settings,
        ISecretStore secretStore,
        ILogger<SonioxRealtimeV6Client> logger)
        : this(settings, secretStore, logger, ConnectSocketAsync) { }

    public SonioxRealtimeV6Client(AppSettings settings, ISecretStore secretStore,
        ILogger<SonioxRealtimeV6Client> logger, Func<Uri, CancellationToken, Task<WebSocket>> connectSocket)
    {
        _settings = settings;
        _secretStore = secretStore;
        _logger = logger;
        _connectSocket = connectSocket;
    }

    public async Task ConnectAsync(RealtimeSessionOptions options, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.CompareExchange(ref _connected, 1, 0) != 0)
            throw new InvalidOperationException(AppText.Get("Transcription.LiveAlreadyConnected"));
        _currentOptions = options;
        _isUserClosing = false;
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            await OpenAndConfigureSocketAsync(options, _sessionCts.Token).ConfigureAwait(false);
            var sessionToken = _sessionCts.Token;
            _receiveLoopTask = Task.Run(() => ReceiveLoopAsync(sessionToken), CancellationToken.None);
            _keepAliveLoopTask = Task.Run(() => KeepAliveLoopAsync(sessionToken), CancellationToken.None);
        }
        catch
        {
            _socket?.Dispose();
            _socket = null;
            _sessionCts.Dispose();
            _sessionCts = null;
            Interlocked.Exchange(ref _connected, 0);
            SetState(RealtimeConnectionState.Faulted);
            throw;
        }
    }

    public async Task SendAudioAsync(ReadOnlyMemory<byte> pcm16kMonoBytes, CancellationToken ct = default)
    {
        if (pcm16kMonoBytes.IsEmpty)
            return;

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_socket?.State != WebSocketState.Open)
                return;

            await _socket.SendAsync(pcm16kMonoBytes, WebSocketMessageType.Binary, endOfMessage: true, ct)
                .ConfigureAwait(false);
            _lastClientActivityUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public Task SendFinalizeAsync(CancellationToken ct = default)
        => SendControlJsonAsync("""{"type":"finalize"}""", ct);

    public Task SendKeepAliveAsync(CancellationToken ct = default)
        => SendControlJsonAsync("""{"type":"keepalive"}""", ct);

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _isUserClosing = true;
        try
        {
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_socket?.State == WebSocketState.Open)
                {
                    // Empty binary message signals end-of-audio cleanly to Soniox.
                    await _socket.SendAsync(ReadOnlyMemory<byte>.Empty, WebSocketMessageType.Binary, true, ct)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Non-fatal error while closing Soniox WebSocket.");
        }

        // Allow the server's final tokens to drain after end-of-audio. Never wait
        // indefinitely, and never open another (potentially paid) connection.
        if (_receiveLoopTask is not null && !ct.IsCancellationRequested)
        {
            try { await _receiveLoopTask.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }
        _sessionCts?.Cancel();
        if (_receiveLoopTask is not null)
        {
            try { await _receiveLoopTask.ConfigureAwait(false); } catch { }
        }
        if (_keepAliveLoopTask is not null)
        {
            try { await _keepAliveLoopTask.ConfigureAwait(false); } catch { }
        }

        _socket?.Dispose();
        _socket = null;
        _sessionCts?.Dispose();
        _sessionCts = null;
        Interlocked.Exchange(ref _connected, 0);
        SetState(RealtimeConnectionState.Disconnected);
    }

    private async Task OpenAndConfigureSocketAsync(RealtimeSessionOptions options, CancellationToken ct)
    {
        var apiKey = _secretStore.Load().SonioxApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(AppText.Get("Message069"));

        SetState(RealtimeConnectionState.Connecting);

        _socket?.Dispose();
        if (!Uri.TryCreate(_settings.SonioxRealtimeEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "wss" || !string.IsNullOrEmpty(endpoint.UserInfo))
            throw new InvalidOperationException(AppText.Get("Transcription.InvalidConfiguration"));
        _socket = await _connectSocket(endpoint, ct).ConfigureAwait(false);

        var configJson = BuildConfigPayload(apiKey, options);
        var configBytes = Encoding.UTF8.GetBytes(configJson);

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(configBytes, WebSocketMessageType.Text, endOfMessage: true, ct)
                .ConfigureAwait(false);
            _lastClientActivityUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _sendLock.Release();
        }

        SetState(RealtimeConnectionState.Connected);
    }

    private static async Task<WebSocket> ConnectSocketAsync(Uri endpoint, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        try
        {
            await socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private async Task SendControlJsonAsync(string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_socket?.State != WebSocketState.Open)
                return;

            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct)
                .ConfigureAwait(false);
            _lastClientActivityUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_socket?.State == WebSocketState.Open &&
                    DateTimeOffset.UtcNow - _lastClientActivityUtc >= KeepAliveInterval)
                {
                    await SendKeepAliveAsync(ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (WebSocketException)
        {
            SetState(RealtimeConnectionState.Faulted);
            ErrorOccurred?.Invoke(this, AppText.Get("Transcription.LiveInterrupted"));
            _sessionCts?.Cancel();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_socket is null || _socket.State != WebSocketState.Open)
                {
                    break;
                }

                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (_isUserClosing)
                        break;

                    SetState(RealtimeConnectionState.Faulted);
                    ErrorOccurred?.Invoke(this, AppText.Get("Transcription.LiveInterrupted"));
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text && ms.Length > 0)
                {
                    var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    var channel = _currentOptions?.Channel ?? AudioChannelKind.Single;
                    var (batch, error) = ParseServerMessage(json, channel);

                    if (!string.IsNullOrEmpty(error))
                    {
                        ErrorOccurred?.Invoke(this, error);
                        SetState(RealtimeConnectionState.Faulted);
                        break;
                    }
                    else if (batch is not null && (batch.Tokens.Count > 0 || batch.Finished))
                    {
                        TokenBatchReceived?.Invoke(this, batch);
                        if (batch.Finished) break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (_isUserClosing || ct.IsCancellationRequested)
                    break;

                _logger.LogWarning("Soniox WebSocket interrupted ({FailureType}); explicit restart required.", ex.GetType().Name);
                SetState(RealtimeConnectionState.Faulted);
                ErrorOccurred?.Invoke(this, AppText.Get("Transcription.LiveInterrupted"));
                break;
            }
        }
        _sessionCts?.Cancel();
    }

    public static string BuildConfigPayload(string apiKey, RealtimeSessionOptions options)
    {
        var root = new JsonObject
        {
            ["api_key"] = apiKey,
            ["model"] = "stt-rt-v6",
            ["audio_format"] = "pcm_s16le",
            ["sample_rate"] = options.SampleRate,
            ["num_channels"] = options.NumChannels,
            ["enable_speaker_diarization"] = options.EnableSpeakerDiarization,
            ["enable_language_identification"] = options.EnableLanguageIdentification,
            ["enable_endpoint_detection"] = options.EnableEndpointDetection,
            ["max_endpoint_delay_ms"] = options.MaxEndpointDelayMs
        };

        var hints = options.Glossary?.LanguageHints is { Count: > 0 }
            ? options.Glossary.LanguageHints
            : new List<string> { options.LanguageA, options.LanguageB };

        var hintsArray = new JsonArray();
        foreach (var h in hints)
            hintsArray.Add(h);
        root["language_hints"] = hintsArray;

        if (options.EnableTwoWayTranslation)
        {
            root["translation"] = new JsonObject
            {
                ["type"] = "two_way",
                ["language_a"] = options.LanguageA,
                ["language_b"] = options.LanguageB
            };
        }

        if (options.Glossary is not null)
        {
            var contextNode = BuildStructuredContextNode(options.Glossary);
            if (contextNode is not null)
                root["context"] = contextNode;
        }

        return root.ToJsonString();
    }

    internal static JsonObject? BuildStructuredContextNode(StructuredGlossary glossary)
    {
        var hasGeneral = glossary.General.Count > 0;
        var hasTerms = glossary.Terms.Count > 0;
        var hasText = !string.IsNullOrWhiteSpace(glossary.BackgroundText);

        if (!hasGeneral && !hasTerms && !hasText)
            return null;

        var ctx = new JsonObject();
        if (hasGeneral)
        {
            var genArr = new JsonArray();
            foreach (var item in glossary.General)
            {
                genArr.Add(new JsonObject
                {
                    ["key"] = item.Key,
                    ["value"] = item.Value
                });
            }
            ctx["general"] = genArr;
        }

        if (hasTerms)
        {
            var termsArr = new JsonArray();
            foreach (var term in glossary.Terms.Where(t => !string.IsNullOrWhiteSpace(t)))
                termsArr.Add(term.Trim());
            ctx["terms"] = termsArr;
        }

        if (hasText)
            ctx["text"] = glossary.BackgroundText;

        return ctx;
    }

    /// <summary>
    /// Pure parser for Soniox stt-rt-v6 JSON frames (unit-testable without network I/O).
    /// </summary>
    public static (RealtimeTokenBatch? Batch, string? Error) ParseServerMessage(
        string json,
        AudioChannelKind channel)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error_message", out var errProp) &&
            errProp.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(errProp.GetString()))
        {
            var code = root.TryGetProperty("error_code", out var codeProp) ? codeProp.ToString() : "unknown";
            return (null, AppText.Get("Transcription.LiveInterrupted"));
        }

        bool finished = root.TryGetProperty("finished", out var finProp) && finProp.ValueKind == JsonValueKind.True;
        var tokens = new List<RealtimeToken>();

        if (root.TryGetProperty("tokens", out var tokensElem) && tokensElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tokensElem.EnumerateArray())
            {
                var text = item.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                var isFinal = item.TryGetProperty("is_final", out var fProp) && fProp.ValueKind == JsonValueKind.True;
                var isEndpoint = string.Equals(text, EndpointTokenMarker, StringComparison.Ordinal);

                var statusStr = item.TryGetProperty("translation_status", out var tsProp)
                    ? tsProp.GetString()
                    : null;

                var translationStatus = statusStr?.ToLowerInvariant() switch
                {
                    "original" => TranslationTokenStatus.Original,
                    "translation" => TranslationTokenStatus.Translation,
                    _ => TranslationTokenStatus.None
                };

                string? lang = item.TryGetProperty("language", out var lProp) && lProp.ValueKind == JsonValueKind.String
                    ? lProp.GetString()
                    : null;

                string? speaker = item.TryGetProperty("speaker", out var sProp) && sProp.ValueKind != JsonValueKind.Null
                    ? sProp.ToString()
                    : null;

                long? startMs = item.TryGetProperty("start_ms", out var stProp) && stProp.ValueKind == JsonValueKind.Number && stProp.TryGetInt64(out var stVal)
                    ? stVal
                    : null;

                long? endMs = item.TryGetProperty("end_ms", out var enProp) && enProp.ValueKind == JsonValueKind.Number && enProp.TryGetInt64(out var enVal)
                    ? enVal
                    : null;

                tokens.Add(new RealtimeToken(
                    Text: isEndpoint ? string.Empty : text,
                    IsFinal: isFinal || isEndpoint,
                    TranslationStatus: translationStatus,
                    Language: lang,
                    Speaker: speaker,
                    StartMs: startMs,
                    EndMs: endMs,
                    IsEndpoint: isEndpoint));
            }
        }

        return (new RealtimeTokenBatch(channel, tokens, finished), null);
    }

    private void SetState(RealtimeConnectionState state)
    {
        if (ConnectionState == state)
            return;
        ConnectionState = state;
        ConnectionStateChanged?.Invoke(this, state);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await DisconnectAsync().ConfigureAwait(false);
        _sendLock.Dispose();
        _sessionCts?.Dispose();
    }
}
