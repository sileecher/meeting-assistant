using System.Net;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class Phase4To6IntegrationTests : IDisposable
{
    private readonly AppSettings _settings = new()
    {
        DataDirectory = Path.Combine(Path.GetTempPath(), "ma-p46-win-" + Guid.NewGuid().ToString("N"))
    };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_settings.DataDirectory)) Directory.Delete(_settings.DataDirectory, true); } catch { }
    }

    [Fact]
    public void Phase5_DpapiVoiceProfileProtector_EncryptsAndRoundTripsLocally()
    {
        var protector = new DpapiVoiceProfileProtector();
        var plain = Encoding.UTF8.GetBytes("{\"DisplayName\":\"Ayşe\",\"Embeddings\":[[0.5,0.5]]}");
        var cipher = protector.Protect(plain);
        Assert.NotEqual(plain, cipher);
        Assert.DoesNotContain("Ayşe", Encoding.UTF8.GetString(cipher));
        var roundTrip = protector.Unprotect(cipher);
        Assert.Equal(plain, roundTrip);
    }

    [Fact]
    public async Task Phase5_SherpaVoiceEmbeddingExtractor_ReportsUnsupportedWhenModelMissingWithZeroHttp()
    {
        int calls = 0;
        using var http = new HttpClient(new DenyHttpHandler(() => calls++));
        var models = new LocalModelManager(_settings, http);
        var extractor = new SherpaOnnxVoiceEmbeddingExtractor(_settings, models);

        Assert.False(extractor.IsSupported);
        Assert.Null(await extractor.ExtractEmbeddingAsync(new float[16000]));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Phase4_InvalidNewReportNeverOverwritesLastValidReport_AndIdentityChangeMissesCache()
    {
        var repo = new SqliteMeetingRepository(_settings);
        await repo.InitializeAsync();
        var meeting = new MeetingRecord
        {
            Title = "Cache & Preservation",
            Status = MeetingStatus.TranscriptReady,
            TranscriptSource = TranscriptSourceMode.AsyncRefined,
            ActiveTranscriptRunId = "run-1"
        };
        await repo.UpsertMeetingAsync(meeting);

        var spk = new SpeakerRecord { MeetingId = meeting.Id, RawLabel = "diar_ch_1", DisplayName = "Ece" };
        var seg = new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spk.Id, SeqNo = 1, StartMs = 0, EndMs = 3000, Text = "Raporu Cuma göndereceğim." };
        await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [spk], [seg]);

        int httpCalls = 0;
        bool returnInvalid = false;
        using var http = new HttpClient(new FuncHandler(_ =>
        {
            httpCalls++;
            var content = returnInvalid
                ? "{\"meeting_type\":\"Planning\"}" // Invalid missing required fields!
                : JsonSerializer.Serialize(new
                {
                    meeting_type = "Planning",
                    meeting_type_label = new { tr = "Planlama", en = "Planning" },
                    meeting_type_rationale = new { tr = "Planlama", en = "Planning" },
                    meeting_type_evidence = new[] { new { segment_id = seg.Id, quote = "Raporu Cuma göndereceğim." } },
                    executive_summary = new { tr = "Rapor Cuma gönderilecek.", en = "The report will be sent on Friday." },
                    executive_summary_evidence = new[] { new { segment_id = seg.Id, quote = "Raporu Cuma göndereceğim." } },
                    topics = Array.Empty<object>(),
                    decisions = Array.Empty<object>(),
                    consensus_points = Array.Empty<object>(),
                    disagreements = Array.Empty<object>(),
                    action_items = new[]
                    {
                        new
                        {
                            task = new { tr = "Raporu göndermek", en = "Send the report" },
                            assignee_speaker_id = spk.Id,
                            due_date_text = "Cuma",
                            evidence = new[] { new { segment_id = seg.Id, quote = "Raporu Cuma göndereceğim." } }
                        }
                    },
                    speaker_name_suggestions = Array.Empty<object>(),
                    open_questions = Array.Empty<object>()
                });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    model = "gpt-6-luna",
                    choices = new[] { new { finish_reason = "stop", message = new { content } } },
                    usage = new { prompt_tokens = 80, completion_tokens = 40, total_tokens = 120 }
                }), Encoding.UTF8, "application/json")
            };
        }));

        _settings.OpenAiApiBaseUrl = "https://example.invalid/v1";
        var openAi = new OpenAiGpt54MiniProvider(http, _settings, new FixedSecrets("synthetic-key"), NullLogger<OpenAiGpt54MiniProvider>.Instance);
        await using var orchestrator = new JobOrchestrator(
            _settings, new FixedSecrets("synthetic-key"), repo, new MediaFoundationEncoderService(_settings),
            new UnusedStt(), new TranscriptPostProcessor(_settings), openAi, new ReportValidator(),
            NullLogger<JobOrchestrator>.Instance);

        // 1. First run saves valid v1 report
        await orchestrator.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(1, httpCalls);
        var saved1 = await repo.GetLatestReportAsync(meeting.Id);
        Assert.NotNull(saved1);
        Assert.Equal(1, saved1!.Version);

        // 2. Identical rerun hits AnalysisIdentity cache -> 0 new HTTP calls!
        await orchestrator.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(1, httpCalls);

        // 3. Changing reasoning_effort invalidates AnalysisIdentity (cannot be bypassed by InputFingerprint+ModelName!)
        //    AND when provider returns invalid JSON, the last valid report (v1) is NOT overwritten!
        _settings.OpenAiReasoningEffort = "low";
        returnInvalid = true;
        await orchestrator.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(2, httpCalls);

        var afterInvalid = await repo.GetLatestReportAsync(meeting.Id);
        Assert.NotNull(afterInvalid);
        Assert.Equal(saved1.Id, afterInvalid!.Id);
        Assert.Equal(saved1.ReportJson, afterInvalid.ReportJson);
    }

    private sealed class FixedSecrets(string key) : ISecretStore
    {
        public ApiSecrets Load() => new(key);
        public void Save(ApiSecrets secrets) { }
    }

    private sealed class UnusedStt : IAsyncSttProvider
    {
        public string ProviderName => "whisper_local";
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("STT must not be called.");
    }

    private sealed class DenyHttpHandler(Action onCall) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onCall();
            throw new InvalidOperationException("Network must not be called.");
        }
    }

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
