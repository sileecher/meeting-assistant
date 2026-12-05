using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Asynchronous batch STT + diarization adapter for Soniox stt-async-v6.
/// Supports StructuredContext, language hints, crash-recovery polling, and remote file deletion.
/// </summary>
public sealed class SonioxAsyncV6Provider : IAsyncSttProvider
{
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ILogger<SonioxAsyncV6Provider> _logger;

    public string ProviderName => "soniox_async_v6";

    public SonioxAsyncV6Provider(
        HttpClient httpClient,
        AppSettings settings,
        ISecretStore secretStore,
        ILogger<SonioxAsyncV6Provider> logger)
    {
        _http = httpClient;
        _settings = settings;
        _secretStore = secretStore;
        _logger = logger;
    }

    public async Task<string> UploadAudioAsync(string localAudioPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var req = CreateRequest(HttpMethod.Post, "/files");
        using var form = new MultipartFormDataContent();
        await using var fileStream = File.OpenRead(localAudioPath);
        using var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(streamContent, "file", Path.GetFileName(localAudioPath));
        req.Content = form;

        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        EnsureSuccess(resp);

        using var doc = JsonDocument.Parse(body);
        var fileId = doc.RootElement.GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(fileId))
            throw new InvalidOperationException(AppText.Get("Message063"));

        _logger.LogInformation("Uploaded audio to Soniox Files API: {FileId}", fileId);
        return fileId;
    }

    public async Task<string> StartTranscriptionJobAsync(
        string externalFileId,
        AsyncSttOptions options,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var payload = new JsonObject
        {
            ["model"] = "stt-async-v6",
            ["file_id"] = externalFileId,
            ["enable_speaker_diarization"] = options.EnableSpeakerDiarization,
            ["enable_language_identification"] = options.EnableLanguageIdentification
        };

        var hints = options.Glossary?.LanguageHints is { Count: > 0 }
            ? options.Glossary.LanguageHints
            : new List<string> { "tr", "en" };

        var hintsArr = new JsonArray();
        foreach (var h in hints)
            hintsArr.Add(h);
        payload["language_hints"] = hintsArr;

        if (options.Glossary is not null)
        {
            var ctx = SonioxRealtimeV6Client.BuildStructuredContextNode(options.Glossary);
            if (ctx is not null)
                payload["context"] = ctx;
        }

        using var req = CreateRequest(HttpMethod.Post, "/transcriptions");
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        EnsureSuccess(resp);

        using var doc = JsonDocument.Parse(body);
        var jobId = doc.RootElement.GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(jobId))
            throw new InvalidOperationException(AppText.Get("Message064"));

        _logger.LogInformation("Started Soniox async job {JobId} for file {FileId}", jobId, externalFileId);
        return jobId;
    }

    public async Task<AsyncSttJobState> GetJobStatusAsync(string externalJobId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var req = CreateRequest(HttpMethod.Get, $"/transcriptions/{Uri.EscapeDataString(externalJobId)}");
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        EnsureSuccess(resp);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var rawStatus = root.TryGetProperty("status", out var sProp) && sProp.ValueKind == JsonValueKind.String ? sProp.GetString()?.ToLowerInvariant() : null;
        var errorMessage = root.TryGetProperty("error_message", out var eProp) && eProp.ValueKind == JsonValueKind.String
            ? AppText.Get("Transcription.JobFailed")
            : null;

        var status = rawStatus switch
        {
            "completed" => AsyncSttJobStatus.Completed,
            "error" or "failed" => AsyncSttJobStatus.Failed,
            "processing" or "transcribing" or "downloading" => AsyncSttJobStatus.Processing,
            "queued" => AsyncSttJobStatus.Queued,
            _ => throw new InvalidDataException(AppText.Format("Message065", (rawStatus)))
        };

        return new AsyncSttJobState(externalJobId, status, errorMessage);
    }

    public async Task<AsyncSttTranscriptResult> FetchTranscriptAsync(string externalJobId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var req = CreateRequest(HttpMethod.Get, $"/transcriptions/{Uri.EscapeDataString(externalJobId)}/transcript");
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        EnsureSuccess(resp);

        return ParseTranscriptPayload(externalJobId, body);
    }

    public Task DeleteRemoteFileAsync(string externalFileId, CancellationToken ct = default) =>
        DeleteAsync($"/files/{Uri.EscapeDataString(externalFileId)}", ct);

    public Task DeleteRemoteTranscriptionAsync(string externalJobId, CancellationToken ct = default) =>
        DeleteAsync($"/transcriptions/{Uri.EscapeDataString(externalJobId)}", ct);

    private async Task DeleteAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var req = CreateRequest(HttpMethod.Delete, path);
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.NotFound)
            EnsureSuccess(resp);
    }

    public static AsyncSttTranscriptResult ParseTranscriptPayload(string externalJobId, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var tokens = new List<AsyncSttToken>();

        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("tokens", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(AppText.Get("Message066"));

        if (doc.RootElement.TryGetProperty("id", out var id) &&
            (id.ValueKind != JsonValueKind.String || id.GetString() != externalJobId))
            throw new InvalidDataException(AppText.Get("Message066"));

        foreach (var item in arr.EnumerateArray())
        {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("text", out var tokenText) || tokenText.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException(AppText.Get("Message066"));
                var text = item.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
                var startMs = item.TryGetProperty("start_ms", out var stProp) && stProp.ValueKind == JsonValueKind.Number &&
                    stProp.TryGetInt64(out var st) ? Math.Max(0, st) : tokens.LastOrDefault()?.EndMs ?? 0;
                var endMs = item.TryGetProperty("end_ms", out var enProp) && enProp.ValueKind == JsonValueKind.Number &&
                    enProp.TryGetInt64(out var en) ? Math.Max(startMs, en) : startMs;
                var speaker = item.TryGetProperty("speaker", out var spProp) && spProp.ValueKind != JsonValueKind.Null
                    ? spProp.ToString()
                    : null;
                var language = item.TryGetProperty("language", out var lProp) && lProp.ValueKind == JsonValueKind.String
                    ? lProp.GetString()
                    : null;
                var conf = item.TryGetProperty("confidence", out var cProp) && cProp.ValueKind == JsonValueKind.Number &&
                    cProp.TryGetDouble(out var c) ? c : 1.0;

            tokens.Add(new AsyncSttToken(text, startMs, endMs, speaker, language, conf));
        }

        var rawText = doc.RootElement.TryGetProperty("text", out var fullText) && fullText.ValueKind == JsonValueKind.String
            ? fullText.GetString()
            : null;
        if (tokens.All(token => string.IsNullOrWhiteSpace(token.Text)) && !string.IsNullOrWhiteSpace(rawText))
            throw new InvalidDataException(AppText.Get("Message067"));
        return new AsyncSttTranscriptResult(externalJobId, tokens, rawText);
    }

    public void ValidateConfiguration()
    {
        var apiKey = _secretStore.Load().SonioxApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(AppText.Get("Message068"));

        var baseUrl = _settings.SonioxApiBaseUrl?.TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
            throw new InvalidOperationException(AppText.Get("Transcription.InvalidConfiguration"));
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        ValidateConfiguration();
        var apiKey = _secretStore.Load().SonioxApiKey;
        var baseUrl = _settings.SonioxApiBaseUrl.TrimEnd('/');
        var req = new HttpRequestMessage(method, $"{baseUrl}{relativePath}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return req;
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var key = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Transcription.Authentication",
            HttpStatusCode.TooManyRequests => "Transcription.RateLimited",
            HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType or HttpStatusCode.UnprocessableEntity => "Transcription.InvalidRequest",
            _ => "Transcription.ServiceFailure"
        };
        // Do not include provider bodies/reason phrases: they may echo private input.
        throw new HttpRequestException(AppText.Get(key), null, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try { return await _http.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(AppText.Get("Transcription.ServiceFailure"), null, ex.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(AppText.Get("Message047"));
        }
    }
}
