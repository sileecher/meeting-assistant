using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Isolated REST client for opt-in Soniox Async transcription (completed audio files only).
/// Enforces offline mode, official HTTPS endpoint restriction, zero-redirect auth protection,
/// randomized PII-free upload filenames, and strict no-PII/no-secret logging.
/// </summary>
public sealed class SonioxAsyncClient
{
    public const string OfficialHost = "api.soniox.com";
    public const string OfficialBaseUrl = "https://api.soniox.com/v1";

    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;
    private readonly bool _allowNonOfficialHostForTesting;

    public SonioxAsyncClient(HttpClient httpClient, string? baseUrl = null, bool allowNonOfficialHostForTesting = false)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _allowNonOfficialHostForTesting = allowNonOfficialHostForTesting;
        var raw = string.IsNullOrWhiteSpace(baseUrl) ? OfficialBaseUrl : baseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(raw + "/", UriKind.Absolute, out var parsed))
            throw new ArgumentException("Invalid Soniox Async base URL.", nameof(baseUrl));
        ValidateEndpointUri(parsed, allowNonOfficialHostForTesting);
        _baseUri = parsed;
    }

    public static HttpClient CreateHardenedHttpClient(HttpMessageHandler? innerHandler = null)
    {
        var handler = innerHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler, disposeHandler: innerHandler is null)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
    }

    public static bool IsOfflineBlocked() =>
        Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") == "1";

    public async Task<string> UploadFileAsync(string localAudioPath, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        if (!File.Exists(localAudioPath))
            throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidAudio, AppText.Get("Recording.InvalidAudio"));

        await using var fileStream = new FileStream(
            localAudioPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024, useAsync: true);
        return await UploadStreamAsync(fileStream, Path.GetExtension(localAudioPath), apiKey, ct).ConfigureAwait(false);
    }

    public async Task<string> UploadStreamAsync(Stream audioStream, string? fileExtension, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        ArgumentNullException.ThrowIfNull(audioStream);

        var ext = fileExtension;
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 10 || !ext.All(c => c == '.' || char.IsLetterOrDigit(c)))
            ext = ".m4a";
        // Randomized PII-free upload filename; never transmit local paths or user meeting titles.
        var anonymizedFileName = $"audio-{Guid.NewGuid():N}{ext.ToLowerInvariant()}";

        if (audioStream.CanSeek)
            audioStream.Position = 0;

        using var content = new MultipartFormDataContent();
        using var streamContent = new StreamContent(audioStream, 64 * 1024);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(ResolveMimeType(ext));
        content.Add(streamContent, "file", anonymizedFileName);

        using var request = CreateRequest(HttpMethod.Post, "files", apiKey);
        request.Content = content;

        using var response = await SendCheckedAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseRequiredId(body, "id", "file_id");
    }

    public async Task<string> CreateTranscriptionAsync(
        string fileId,
        string model,
        IReadOnlyList<string> languageHints,
        IReadOnlyList<string> contextTerms,
        string clientReferenceId,
        string apiKey,
        CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(model) ? AppSettings.DefaultSonioxAsyncModel : model.Trim(),
            ["file_id"] = fileId,
            ["enable_speaker_diarization"] = true,
            ["enable_language_identification"] = true,
            ["client_reference_id"] = clientReferenceId
        };

        var hints = languageHints
            .Select(h => h.Trim().ToLowerInvariant())
            .Where(h => h.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (hints.Length > 0)
            payload["language_hints"] = hints;

        var terms = contextTerms
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(200)
            .ToArray();
        if (terms.Length > 0)
            payload["context"] = new Dictionary<string, object> { ["terms"] = terms };

        using var request = CreateRequest(HttpMethod.Post, "transcriptions", apiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await SendCheckedAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseRequiredId(body, "id", "transcription_id");
    }

    public async Task<SonioxRemoteTranscriptionStatus> GetTranscriptionStatusAsync(
        string transcriptionId, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        ValidateResourceId(transcriptionId, nameof(transcriptionId));

        using var request = CreateRequest(HttpMethod.Get, $"transcriptions/{Uri.EscapeDataString(transcriptionId)}", apiKey);
        using var response = await SendCheckedAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()!.Trim().ToLowerInvariant()
                : throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Missing transcription status.");
            var errMsg = root.TryGetProperty("error_message", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString()
                : root.TryGetProperty("error", out var e2) && e2.ValueKind == JsonValueKind.String
                    ? e2.GetString()
                    : null;
            return new SonioxRemoteTranscriptionStatus(transcriptionId, status, errMsg);
        }
        catch (JsonException ex)
        {
            throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Invalid transcription status JSON.", innerException: ex);
        }
    }

    public async Task<SonioxRemoteTranscriptPayload> GetTranscriptAsync(
        string transcriptionId, AudioChannelKind channel, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        ValidateResourceId(transcriptionId, nameof(transcriptionId));

        using var request = CreateRequest(HttpMethod.Get, $"transcriptions/{Uri.EscapeDataString(transcriptionId)}/transcript", apiKey);
        using var response = await SendCheckedAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseTranscriptPayload(transcriptionId, channel, body);
    }

    /// <summary>
    /// Deletes a remote transcription. Returns true if deleted or already gone (404);
    /// throws SonioxAsyncException on 409 / transient / auth errors.
    /// </summary>
    public async Task<bool> DeleteTranscriptionAsync(string transcriptionId, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        ValidateResourceId(transcriptionId, nameof(transcriptionId));

        using var request = CreateRequest(HttpMethod.Delete, $"transcriptions/{Uri.EscapeDataString(transcriptionId)}", apiKey);
        using var response = await SendRawAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return true;
        ThrowForStatus(response);
        return false;
    }

    /// <summary>
    /// Deletes a remote uploaded file. Returns true if deleted or already gone (404);
    /// throws SonioxAsyncException on 409 / transient / auth errors.
    /// </summary>
    public async Task<bool> DeleteFileAsync(string fileId, string apiKey, CancellationToken ct = default)
    {
        EnsureOnlineAndAuthorized(apiKey);
        ValidateResourceId(fileId, nameof(fileId));

        using var request = CreateRequest(HttpMethod.Delete, $"files/{Uri.EscapeDataString(fileId)}", apiKey);
        using var response = await SendRawAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return true;
        ThrowForStatus(response);
        return false;
    }

    internal static SonioxRemoteTranscriptPayload ParseTranscriptPayload(
        string transcriptionId, AudioChannelKind channel, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tokens", out var tokensElem) || tokensElem.ValueKind != JsonValueKind.Array)
                throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Soniox transcript payload missing tokens array.");

            string channelPrefix = channel switch
            {
                AudioChannelKind.LocalMic => "mic",
                AudioChannelKind.RemoteLoopback => "remote",
                _ => "ch"
            };

            var tokens = new List<AsyncSttToken>();
            int seq = 0;
            foreach (var elem in tokensElem.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                    continue;
                var text = elem.TryGetProperty("text", out var tProp) && tProp.ValueKind == JsonValueKind.String
                    ? tProp.GetString() ?? string.Empty
                    : string.Empty;
                if (text.Length == 0)
                    continue;

                long startMs = ReadInt64(elem, "start_ms", 0);
                long endMs = ReadInt64(elem, "end_ms", startMs);
                if (endMs < startMs)
                    endMs = startMs;

                string? rawSpeaker = null;
                if (elem.TryGetProperty("speaker", out var spkProp))
                {
                    if (spkProp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(spkProp.GetString()))
                        rawSpeaker = $"soniox_{channelPrefix}_{spkProp.GetString()!.Trim()}";
                    else if (spkProp.ValueKind == JsonValueKind.Number && spkProp.TryGetInt32(out int spkNum))
                        rawSpeaker = $"soniox_{channelPrefix}_{spkNum}";
                }

                string? language = elem.TryGetProperty("language", out var langProp) && langProp.ValueKind == JsonValueKind.String
                    ? langProp.GetString()
                    : null;

                double? confidence = elem.TryGetProperty("confidence", out var confProp) && confProp.ValueKind == JsonValueKind.Number
                    ? confProp.GetDouble()
                    : null;

                var precision = (startMs == 0 && endMs == 0 && seq > 0)
                    ? TokenTimingPrecision.Unknown
                    : (text.Length > 0 && !char.IsWhiteSpace(text[0]) && seq > 0 ? TokenTimingPrecision.Subword : TokenTimingPrecision.Word);

                tokens.Add(new AsyncSttToken(
                    Text: text,
                    StartMs: startMs,
                    EndMs: endMs,
                    Speaker: rawSpeaker,
                    Language: language,
                    Confidence: confidence,
                    TimingPrecision: precision,
                    Sequence: seq));
                seq++;
            }

            string? fullText = root.TryGetProperty("text", out var ft) && ft.ValueKind == JsonValueKind.String
                ? ft.GetString()
                : null;

            return new SonioxRemoteTranscriptPayload(transcriptionId, tokens, fullText);
        }
        catch (SonioxAsyncException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Invalid Soniox transcript JSON.", innerException: ex);
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, string apiKey)
    {
        var uri = new Uri(_baseUri, relativePath);
        ValidateEndpointUri(uri, _allowNonOfficialHostForTesting);
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    private async Task<HttpResponseMessage> SendCheckedAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await SendRawAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            using (response)
                ThrowForStatus(response);
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            // Never allow redirects to leak Authorization headers to another host.
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                using (response)
                    throw new SonioxAsyncException(SonioxAsyncErrorKind.Unauthorized, "Unexpected HTTP redirect rejected for credential safety.", (int)response.StatusCode);
            }
            return response;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new SonioxAsyncException(SonioxAsyncErrorKind.Timeout, "Soniox Async request timed out.", innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SonioxAsyncException(SonioxAsyncErrorKind.TransientServer, "Network error communicating with Soniox Async.", innerException: ex);
        }
    }

    private static void ThrowForStatus(HttpResponseMessage response)
    {
        int code = (int)response.StatusCode;
        TimeSpan? retryAfter = null;
        if (response.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta.HasValue)
                retryAfter = ra.Delta.Value;
            else if (ra.Date.HasValue)
            {
                var diff = ra.Date.Value - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                    retryAfter = diff;
            }
        }

        var kind = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => SonioxAsyncErrorKind.Unauthorized,
            HttpStatusCode.PaymentRequired => SonioxAsyncErrorKind.InsufficientBalance,
            HttpStatusCode.TooManyRequests => SonioxAsyncErrorKind.RateLimited,
            HttpStatusCode.Conflict => SonioxAsyncErrorKind.TransientServer,
            >= HttpStatusCode.InternalServerError => SonioxAsyncErrorKind.TransientServer,
            _ => SonioxAsyncErrorKind.RemoteJobError
        };
        throw new SonioxAsyncException(kind, $"Soniox Async HTTP {code}.", code, retryAfter);
    }

    private static string ParseRequiredId(string json, params string[] candidates)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var name in candidates)
            {
                if (doc.RootElement.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    var val = prop.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        return val;
                }
            }
        }
        catch (JsonException ex)
        {
            throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Invalid JSON response from Soniox Async.", innerException: ex);
        }
        throw new SonioxAsyncException(SonioxAsyncErrorKind.InvalidPayload, "Response missing required resource identifier.");
    }

    private static long ReadInt64(JsonElement elem, string propertyName, long fallback)
    {
        if (!elem.TryGetProperty(propertyName, out var prop))
            return fallback;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt64(out var i64)) return i64;
            if (prop.TryGetDouble(out var dbl)) return (long)Math.Round(dbl);
        }
        return fallback;
    }

    private static void EnsureOnlineAndAuthorized(string apiKey)
    {
        if (IsOfflineBlocked())
            throw new SonioxAsyncException(SonioxAsyncErrorKind.OfflineBlocked, AppText.Get("Soniox.OfflineBlocked"));
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new SonioxAsyncException(SonioxAsyncErrorKind.MissingApiKey, AppText.Get("Soniox.MissingKey"));
    }

    private static void ValidateResourceId(string id, string paramName)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200 || id.Contains('/') || id.Contains('\\') || id.Contains(".."))
            throw new ArgumentException("Invalid remote resource identifier.", paramName);
    }

    private static void ValidateEndpointUri(Uri uri, bool allowNonOfficialForTesting)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Soniox Async endpoint must use HTTPS.");
        if (!allowNonOfficialForTesting && !string.Equals(uri.Host, OfficialHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Soniox Async endpoint must target the official api.soniox.com host.");
    }

    private static string ResolveMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".m4a" or ".mp4" => "audio/mp4",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        ".flac" => "audio/flac",
        _ => "application/octet-stream"
    };
}
