using System.Net;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class AnalysisCacheIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public AnalysisCacheIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MeetingAssistant_4BTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task JobOrchestrator_CachesReportByAnalysisIdentity_TracksUsage_AndPreservesExistingReportOnFailure()
    {
        var settings = new AppSettings
        {
            DataDirectory = _tempDir,
            OpenAiReportModel = "gpt-5.4-mini",
            AnalysisInputPricePerMillion = 0.40m,
            AnalysisOutputPricePerMillion = 1.60m,
            AnalysisPriceCurrency = "USD"
        };
        var repo = new SqliteMeetingRepository(settings);
        await repo.InitializeAsync();

        var meetingId = "m-4b-1";
        await repo.UpsertMeetingAsync(new MeetingRecord
        {
            Id = meetingId,
            Title = "Architecture Sync",
            Status = MeetingStatus.TranscriptReady,
            TranscriptSource = TranscriptSourceMode.AsyncRefined
        });

        var spk = new SpeakerRecord { Id = "spk-1", MeetingId = meetingId, SourceChannel = AudioChannelKind.RemoteLoopback, RawLabel = "diar_remote_1", DisplayName = "Speaker 1" };
        var seg = new TranscriptSegment { MeetingId = meetingId, SpeakerId = spk.Id, SourceMode = TranscriptSourceMode.AsyncRefined, SeqNo = 1, StartMs = 0, EndMs = 4000, PrimaryLanguage = "en", Text = "We decided to ship Sprint 4B caching today." };
        await repo.ReplaceSpeakersAndSegmentsAsync(meetingId, TranscriptSourceMode.AsyncRefined, [spk], [seg]);

        int httpCalls = 0;
        bool failNext = false;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            httpCalls++;
            if (failNext)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":{\"message\":\"upstream down\"}}", Encoding.UTF8, "application/json") };

            var reportNode = AiOptimizationTests.ReportJson();
            reportNode["meeting_type_evidence"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject { ["segment_id"] = seg.Id, ["quote"] = "We decided to ship Sprint 4B caching today." });
            reportNode["executive_summary_evidence"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject { ["segment_id"] = seg.Id, ["quote"] = "We decided to ship Sprint 4B caching today." });
            reportNode["action_items"] = new System.Text.Json.Nodes.JsonArray();
            var reportJson = reportNode.ToJsonString();
            var payload = JsonSerializer.Serialize(new
            {
                model = "gpt-5.4-mini",
                usage = new { prompt_tokens = 1000, completion_tokens = 250, total_tokens = 1250, prompt_tokens_details = new { cached_tokens = 100 } },
                choices = new[] { new { finish_reason = "stop", message = new { content = reportJson } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }));

        var secrets = new InMemorySecretStore(new ApiSecrets("sk-test-fake-key"));
        var provider = new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance);
        await using var orchestrator = new JobOrchestrator(
            settings, secrets, repo,
            new MediaFoundationEncoderService(settings),
            new NoOpSttProvider(),
            new TranscriptPostProcessor(settings),
            provider,
            new ReportValidator(),
            NullLogger<JobOrchestrator>.Instance);

        // 1. Without explicit requestReport: true -> 0 HTTP calls
        await orchestrator.ProcessMeetingAsync(meetingId, requestReport: false);
        Assert.Equal(0, httpCalls);

        // 2. First explicit request -> 1 HTTP call, persists identity + usage + estimated cost
        await orchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
        Assert.Equal(1, httpCalls);
        var afterFirst = await repo.GetMeetingAsync(meetingId);
        Assert.True(string.IsNullOrEmpty(afterFirst?.ErrorMessage), $"Unexpected error: {afterFirst?.ErrorMessage}");
        var saved = await repo.GetLatestReportAsync(meetingId);
        Assert.NotNull(saved);
        Assert.False(string.IsNullOrWhiteSpace(saved!.AnalysisIdentity));
        Assert.Equal(1000, saved.InputTokens);
        Assert.Equal(250, saved.OutputTokens);
        Assert.Equal(1250, saved.TotalTokens);
        Assert.Equal(100, saved.CachedInputTokens);
        Assert.NotNull(saved.EstimatedCostAmount);
        Assert.Equal("USD", saved.EstimatedCostCurrency);

        // 3. Second explicit request with same transcript/settings -> persistent SQLite cache hit (still 1 HTTP call!)
        await orchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
        Assert.Equal(1, httpCalls);

        // 4. Changing model triggers cache miss; provider failure preserves existing report!
        settings.OpenAiReportModel = "gpt-5.4";
        failNext = true;
        await orchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
        Assert.Equal(2, httpCalls);
        var preserved = await repo.GetLatestReportAsync(meetingId);
        Assert.NotNull(preserved);
        Assert.Equal(saved.Id, preserved!.Id);
        Assert.Equal(saved.ReportJson, preserved.ReportJson);

        // 5. Simulated restart: brand-new repository + orchestrator on the same DB hits persistent cache with 0 HTTP calls!
        settings.OpenAiReportModel = "gpt-5.4-mini";
        failNext = false;
        var restartedRepo = new SqliteMeetingRepository(settings);
        await restartedRepo.InitializeAsync();
        var restartedProvider = new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance);
        await using var restartedOrchestrator = new JobOrchestrator(
            settings, secrets, restartedRepo,
            new MediaFoundationEncoderService(settings),
            new NoOpSttProvider(),
            new TranscriptPostProcessor(settings),
            restartedProvider,
            new ReportValidator(),
            NullLogger<JobOrchestrator>.Instance);
        await restartedOrchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
        Assert.Equal(2, httpCalls); // Zero additional HTTP calls after restart!

        // 6. Verify persistent usage ledger recorded the succeeded attempt with pricing snapshot
        var attempts = await restartedRepo.GetAnalysisAttemptsAsync(meetingId);
        Assert.Single(attempts);
        Assert.Equal("Succeeded", attempts[0].Outcome);
        Assert.False(string.IsNullOrWhiteSpace(attempts[0].PricingSnapshotJson));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(fn(request));
    }

    private sealed class InMemorySecretStore(ApiSecrets secrets) : ISecretStore
    {
        public ApiSecrets Load() => secrets;
        public void Save(ApiSecrets updated) { }
    }

    private sealed class NoOpSttProvider : IAsyncSttProvider
    {
        public string ProviderName => "noop";
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string audioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
