using System.Net;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class SonioxProviderTests
{
    [Fact]
    public async Task MockedHttpWorkflowUsesDocumentedContractAndOneSubmission()
    {
        var calls = new List<string>();
        using var handler = new Handler(async request =>
        {
            calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            var path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Delete) return new(HttpStatusCode.NoContent);
            if (path == "/v1/files")
            {
                Assert.Contains("multipart/form-data", request.Content!.Headers.ContentType!.ToString());
                return Json("""{"id":"file"}""");
            }
            if (request.Method == HttpMethod.Post)
            {
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal("stt-async-v6", payload.RootElement.GetProperty("model").GetString());
                Assert.Equal("file", payload.RootElement.GetProperty("file_id").GetString());
                Assert.True(payload.RootElement.GetProperty("enable_speaker_diarization").GetBoolean());
                return Json("""{"id":"job"}""");
            }
            return path.EndsWith("/transcript")
                ? Json("""{"id":"job","text":"Merhaba. Hello!","tokens":[{"text":"Merhaba. Hello!","start_ms":0,"end_ms":1000,"speaker":"1","language":"tr"}]}""")
                : Json("""{"id":"job","status":"completed"}""");
        });
        using var http = new HttpClient(handler);
        var provider = Provider(http);
        var path = Path.Combine(Path.GetTempPath(), "ma-upload-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            File.WriteAllBytes(path, new byte[100]);
            var file = await provider.UploadAudioAsync(path);
            var job = await provider.StartTranscriptionJobAsync(file, new());
            Assert.Equal(AsyncSttJobStatus.Completed, (await provider.GetJobStatusAsync(job)).Status);
            Assert.Equal("Merhaba. Hello!", Assert.Single((await provider.FetchTranscriptAsync(job)).Tokens).Text);
            await provider.DeleteRemoteTranscriptionAsync(job); await provider.DeleteRemoteFileAsync(file);
            Assert.Equal(6, calls.Count);
            Assert.Single(calls, c => c == "POST /v1/transcriptions");
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(400)]
    [InlineData(503)]
    public async Task HttpFailuresRetainStatusButNeverEchoPrivateProviderBody(int code)
    {
        int calls = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("PRIVATE_CANARY API_KEY_CANARY"), ReasonPhrase = "PRIVATE_CANARY" });
        }));
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Provider(http).StartTranscriptionJobAsync("file", new()));
        Assert.Equal((HttpStatusCode)code, failure.StatusCode);
        Assert.DoesNotContain("CANARY", failure.ToString()); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task InvalidConfigurationAndMissingKeySendNoRequests()
    {
        int calls = 0;
        using var http = new HttpClient(new Handler(_ => { calls++; return Task.FromResult(Json("{}")); }));
        var invalid = new SonioxAsyncV6Provider(http, new AppSettings { SonioxApiBaseUrl = "http://unsafe.invalid/v1" }, new Secrets(), NullLogger<SonioxAsyncV6Provider>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => invalid.GetJobStatusAsync("job"));
        var missing = new SonioxAsyncV6Provider(http, new AppSettings(), new Secrets(null), NullLogger<SonioxAsyncV6Provider>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => missing.GetJobStatusAsync("job"));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"tokens\":[null]}")]
    [InlineData("{\"tokens\":[{\"text\":42}]}")]
    [InlineData("{\"id\":\"wrong\",\"tokens\":[]}")]
    [InlineData("{\"text\":\"Lost content\",\"tokens\":[]}")]
    public void MalformedTranscriptsCannotBecomeSuccessfulEmptyResults(string json) =>
        Assert.Throws<InvalidDataException>(() => SonioxAsyncV6Provider.ParseTranscriptPayload("job", json));

    [Fact]
    public async Task TimeoutAndCancellationNeverRetryRequests()
    {
        // A token-aware handler represents an in-flight transport without a server.
        var handler = new CancelHandler();
        using var cancellable = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(30) };
        await Assert.ThrowsAsync<TimeoutException>(() => Provider(cancellable).GetJobStatusAsync("job"));
        Assert.Equal(1, handler.Calls);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Provider(cancellable).GetJobStatusAsync("job", cancel.Token));
        Assert.Equal(1, handler.Calls);
    }

    private static SonioxAsyncV6Provider Provider(HttpClient http) => new(http, new AppSettings(), new Secrets(), NullLogger<SonioxAsyncV6Provider>.Instance);
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
    private sealed class CancelHandler : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Calls++; await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new InvalidOperationException(); }
    }
    private sealed class Secrets(string? key = "synthetic-key") : ISecretStore
    {
        public ApiSecrets Load() => new(key, null);
        public void Save(ApiSecrets secrets) => throw new NotSupportedException();
    }
}
