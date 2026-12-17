using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class Phase1To3IntegrationTests : IDisposable
{
    private readonly AppSettings _settings = new()
    {
        DataDirectory = Path.Combine(Path.GetTempPath(), "ma-p123-win-" + Guid.NewGuid().ToString("N"))
    };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_settings.DataDirectory)) Directory.Delete(_settings.DataDirectory, true); } catch { }
    }

    [Fact]
    public void Phase1_WhisperExtractTimedTokens_UsesReliableSubwordsAndFallsBackWithoutFabricating()
    {
        // Reliable subword/word timestamps with region offset
        var candidates = new (string Text, long StartMs, long EndMs, double? Confidence)[]
        {
            ("Hello", 10_000, 10_400, 0.96),
            (" world", 10_450, 10_900, 0.94),
            ("!", 10_900, 11_000, 0.90)
        };
        var timed = WhisperLocalProvider.ExtractTimedTokens("Hello world!", 10_000, 11_000, "en", 0.95, candidates, 20_000);
        Assert.Equal(2, timed.Count);
        Assert.Equal("Hello", timed[0].Text);
        Assert.Equal(10_000, timed[0].StartMs);
        Assert.Equal(" world!", timed[1].Text);
        Assert.Equal(TokenTimingPrecision.Word, timed[0].TimingPrecision);
        Assert.Equal(TokenTimingPrecision.Subword, timed[1].TimingPrecision);

        // Missing or unreliable/collapsed timestamps -> fall back to segment boundary without fabricating word times
        var collapsed = new (string Text, long StartMs, long EndMs, double? Confidence)[]
        {
            ("Hello", 10_000, 11_000, 0.96),
            (" world!", 10_000, 11_000, 0.94)
        };
        var fallback = WhisperLocalProvider.ExtractTimedTokens("Hello world!", 10_000, 11_000, "en", 0.95, collapsed, 20_000);
        var single = Assert.Single(fallback);
        Assert.Equal("Hello world!", single.Text);
        Assert.Equal(TokenTimingPrecision.Segment, single.TimingPrecision);
    }

    [Fact]
    public void Phase3_DpapiSonioxSecretStore_IsIsolatedFromOpenAiAndRespectsOfflineMode()
    {
        var openAiStore = new DpapiSecretStore(_settings);
        var sonioxStore = new DpapiSonioxSecretStore(_settings);

        openAiStore.Save(new ApiSecrets("synthetic-openai-key"));
        sonioxStore.SaveSonioxAsyncApiKey("synthetic-soniox-v2-key");

        Assert.Equal("synthetic-openai-key", openAiStore.Load().OpenAiApiKey);
        Assert.Equal("synthetic-soniox-v2-key", sonioxStore.LoadSonioxAsyncApiKey());
        Assert.True(File.Exists(_settings.SecretsPath));
        Assert.True(File.Exists(_settings.SonioxSecretsPath));

        // Clearing Soniox key NEVER affects OpenAI key
        sonioxStore.ClearSonioxAsyncApiKey();
        Assert.Null(sonioxStore.LoadSonioxAsyncApiKey());
        Assert.Equal("synthetic-openai-key", openAiStore.Load().OpenAiApiKey);

        // Saving Soniox key NEVER revives legacy SonioxApiKey inside secrets.dpapi
        sonioxStore.SaveSonioxAsyncApiKey("synthetic-soniox-v2-again");
        var openAiPlain = ProtectedData.Unprotect(File.ReadAllBytes(_settings.SecretsPath), null, DataProtectionScope.CurrentUser);
        using var openAiDoc = JsonDocument.Parse(openAiPlain);
        Assert.False(openAiDoc.RootElement.TryGetProperty("SonioxApiKey", out _));

        // Offline mode disables Soniox key discovery completely
        var prevOffline = Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE");
        try
        {
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE", "1");
            Assert.Null(sonioxStore.LoadSonioxAsyncApiKey());
            Assert.False(sonioxStore.HasSonioxAsyncApiKey());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE", prevOffline);
        }
    }

    [Fact]
    public async Task Phase2_RediarizeOnly_MakesZeroSttCalls_AndPreservesPreviousVersionOnFailure()
    {
        var repo = new SqliteMeetingRepository(_settings);
        await repo.InitializeAsync();

        var meeting = await CreateImportedWavMeetingAsync(repo, "Rediarize Test");
        var stt = new CountingLocalStt();
        var diarizer = new CountingDiarizer
        {
            Segments = [new DiarizationSegment(0, 1000, 0), new DiarizationSegment(1000, 2000, 1)]
        };

        await using var orchestrator = CreateOrchestrator(repo, stt, diarizer);
        await orchestrator.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(1, stt.Calls);
        Assert.Equal(1, diarizer.Calls);

        // Rename speaker 1 to verify carryover on RediarizeOnly
        var initial = await repo.GetTranscriptAsync(meeting.Id);
        await repo.RenameSpeakerAsync(initial.Speakers[0].Id, "Can");

        // Run RediarizeOnly -> ZERO STT calls!
        await orchestrator.ProcessOperationAsync(new JobRequest(
            meeting.Id, JobOperationKind.RediarizeOnly, "run-rediar-1", TriggerAction: "user_rediarize_only"));

        Assert.Equal(1, stt.Calls); // Still 1! Zero new Whisper/STT calls!
        Assert.Equal(2, diarizer.Calls);
        var afterRediar = await repo.GetTranscriptAsync(meeting.Id);
        Assert.Contains(afterRediar.Speakers, s => s.DisplayName == "Can");

        // Failed re-extraction keeps previous active transcript completely intact!
        stt.Fail = true;
        await orchestrator.ProcessOperationAsync(new JobRequest(
            meeting.Id, JobOperationKind.LocalTranscribe, "run-fail-1", ForceReextract: true));

        var afterFail = await repo.GetTranscriptAsync(meeting.Id);
        Assert.Equal(afterRediar.Segments.Count, afterFail.Segments.Count);
        Assert.Contains(afterFail.Speakers, s => s.DisplayName == "Can");
    }

    [Fact]
    public async Task Phase3_SonioxOrchestrator_BypassesSherpaDiarizerAndWhisper_AndRegroupsOffline()
    {
        var repo = new SqliteMeetingRepository(_settings);
        await repo.InitializeAsync();
        var meeting = await CreateImportedWavMeetingAsync(repo, "Soniox Pipeline Test");

        var stt = new CountingLocalStt();
        var diarizer = new CountingDiarizer { Segments = [new DiarizationSegment(0, 2000, 0)] };
        var sonioxSecrets = new DpapiSonioxSecretStore(_settings);
        sonioxSecrets.SaveSonioxAsyncApiKey("synthetic-soniox-key");

        int httpCalls = 0;
        using var mockHttp = SonioxAsyncClient.CreateHardenedHttpClient(new FuncHandler(req =>
        {
            httpCalls++;
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                return JsonOk("{\"id\":\"file-p3\"}");
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                return JsonOk("{\"id\":\"tr-p3\"}");
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions/tr-p3"))
                return JsonOk("{\"id\":\"tr-p3\",\"status\":\"completed\"}");
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcript"))
                return JsonOk("{\"tokens\":[{\"text\":\"Hello\",\"start_ms\":0,\"end_ms\":500,\"speaker\":\"1\",\"language\":\"en\"},{\"text\":\" Hi\",\"start_ms\":700,\"end_ms\":1200,\"speaker\":\"2\",\"language\":\"en\"}]}");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        var client = new SonioxAsyncClient(mockHttp, SonioxAsyncClient.OfficialBaseUrl);
        var coordinator = new SonioxAsyncCoordinator(_settings, sonioxSecrets, repo, client, delay: (_, _) => Task.CompletedTask);

        await using var orchestrator = CreateOrchestrator(repo, stt, diarizer, coordinator);

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson)!;
        var inputs = JobOrchestrator.BuildSonioxAudioInputs(tracks, meeting.DurationMs);
        var summary = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", inputs, ["en"], []);
        var consent = new SonioxConsentApproval(meeting.Id, summary.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", ["en"], []);

        await orchestrator.ProcessOperationAsync(new JobRequest(
            meeting.Id, JobOperationKind.SonioxAsyncTranscribe, "run-soniox-1",
            SonioxOptions: new SonioxAsyncRunOptions(consent)));

        // Whisper and Sherpa MUST NOT be invoked for Soniox Async!
        Assert.Equal(0, stt.Calls);
        Assert.Equal(0, diarizer.Calls);
        var transcript = await repo.GetTranscriptAsync(meeting.Id);
        Assert.Equal(2, transcript.Segments.Count);
        Assert.All(transcript.Speakers, spk => Assert.StartsWith("soniox_", spk.RawLabel));

        // RegroupSonioxTokens runs locally with ZERO HTTP, ZERO Whisper, ZERO Sherpa calls!
        int httpCallsBeforeRegroup = httpCalls;
        await orchestrator.ProcessOperationAsync(new JobRequest(
            meeting.Id, JobOperationKind.RegroupSonioxTokens, "run-regroup-1"));
        Assert.Equal(httpCallsBeforeRegroup, httpCalls);
        Assert.Equal(0, stt.Calls);
        Assert.Equal(0, diarizer.Calls);
    }

    [Fact]
    public async Task Phase1_ConcurrentJobs_IsolateProgressPerMeetingAndCancelOnlySelected()
    {
        var repo = new SqliteMeetingRepository(_settings);
        await repo.InitializeAsync();
        var m1 = await CreateImportedWavMeetingAsync(repo, "Meeting Alpha");
        var m2 = await CreateImportedWavMeetingAsync(repo, "Meeting Beta");

        var m1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var m2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseM2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var stt = new BlockingStt(async (path, progress, ct) =>
        {
            if (path.Contains(m1.Id))
            {
                progress?.Report(25);
                m1Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            else
            {
                progress?.Report(80);
                m2Started.TrySetResult();
                await releaseM2.Task.WaitAsync(ct);
            }
            return new AsyncSttTranscriptResult("local", [new AsyncSttToken("Done", 0, 500, null, "en", 0.9)]);
        });

        var eventsByMeeting = new System.Collections.Concurrent.ConcurrentDictionary<string, List<JobProgressEvent>>();
        await using var orchestrator = CreateOrchestrator(repo, stt, diarizer: null);
        orchestrator.ProgressChanged += (_, e) =>
            eventsByMeeting.GetOrAdd(e.MeetingId, _ => new List<JobProgressEvent>()).Add(e);

        var t1 = orchestrator.ProcessMeetingAsync(m1.Id);
        var t2 = orchestrator.ProcessMeetingAsync(m2.Id);
        await Task.WhenAll(m1Started.Task.WaitAsync(TimeSpan.FromSeconds(5)), m2Started.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // Cancel ONLY m1; m2 must continue and complete cleanly!
        Assert.True(orchestrator.CancelMeeting(m1.Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t1);

        releaseM2.TrySetResult();
        await t2;

        Assert.Equal(MeetingStatus.Recorded, (await repo.GetMeetingAsync(m1.Id))!.Status);
        Assert.Equal(MeetingStatus.TranscriptReady, (await repo.GetMeetingAsync(m2.Id))!.Status);
        Assert.Contains(eventsByMeeting[m1.Id], e => e.ProgressPercent == 25);
        Assert.DoesNotContain(eventsByMeeting[m1.Id], e => e.ProgressPercent == 80);
        Assert.Contains(eventsByMeeting[m2.Id], e => e.ProgressPercent == 80);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private JobOrchestrator CreateOrchestrator(
        IMeetingRepository repo, IAsyncSttProvider stt, ISpeakerDiarizer? diarizer, SonioxAsyncCoordinator? soniox = null) =>
        new(_settings, new StubSecrets(), repo, new MediaFoundationEncoderService(_settings),
            stt, new TranscriptPostProcessor(_settings), new StubReportProvider(), new ReportValidator(),
            NullLogger<JobOrchestrator>.Instance, diarizer, soniox);

    private async Task<MeetingRecord> CreateImportedWavMeetingAsync(IMeetingRepository repo, string title)
    {
        var id = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(_settings.RecordingsDirectory, id);
        Directory.CreateDirectory(dir);
        var wavPath = Path.Combine(dir, "imported.wav");
        using (var writer = new WaveFileWriter(wavPath, new WaveFormat(16000, 16, 1)))
        {
            var pcm = new byte[32000 * 2]; // 2 seconds
            for (int i = 0; i < 32000; i++)
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 2, 2), (short)(Math.Sin(2 * Math.PI * 440 * i / 16000.0) * 6000));
            writer.Write(pcm, 0, pcm.Length);
        }
        var m4aPath = Path.Combine(dir, "imported.m4a");
        new MediaFoundationEncoderService(_settings).NormalizeImportedMediaToM4a(wavPath, m4aPath);

        var track = new RecordedTrackMetadata(AudioChannelKind.Single, "", "", m4aPath, 44100, 1, 16, 0, 88200);
        var meeting = new MeetingRecord
        {
            Id = id,
            Title = title,
            CaptureMode = CaptureMode.FileImport,
            PreferredLanguage = "en",
            Status = MeetingStatus.Recorded,
            DurationMs = 2000,
            AudioTracksJson = JsonSerializer.Serialize(new[] { track }),
            PlaybackAudioPath = m4aPath
        };
        await repo.UpsertMeetingAsync(meeting);
        return meeting;
    }

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubSecrets : ISecretStore
    {
        public ApiSecrets Load() => new(null);
        public void Save(ApiSecrets secrets) { }
    }

    private sealed class CountingLocalStt : IAsyncSttProvider
    {
        public int Calls;
        public bool Fail;
        public string ProviderName => "whisper_local";
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("Simulated STT failure");
            progress?.Report(100);
            return Task.FromResult(new AsyncSttTranscriptResult("local",
                [new AsyncSttToken("First line.", 0, 900, null, "en", 0.95),
                 new AsyncSttToken("Second line.", 1100, 1900, null, "en", 0.94)]));
        }
    }

    private sealed class BlockingStt(Func<string, IProgress<int>?, CancellationToken, Task<AsyncSttTranscriptResult>> fn) : IAsyncSttProvider
    {
        public string ProviderName => "whisper_local";
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default) =>
            fn(localAudioPath, progress, ct);
    }

    private sealed class CountingDiarizer : ISpeakerDiarizer
    {
        public int Calls;
        public IReadOnlyList<DiarizationSegment> Segments { get; set; } = Array.Empty<DiarizationSegment>();
        public Task<DiarizationResult> DiarizeAsync(string localAudioPath, DiarizationOptions options, IProgress<string>? stageProgress = null, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new DiarizationResult(Segments, Segments.Select(s => s.SpeakerIndex).Distinct().Count(), true, null));
        }
    }

    private sealed class StubReportProvider : IReportProvider
    {
        public string ModelName => "stub";
        public Task<ReportGenerationResult> GenerateBilingualReportAsync(ReportGenerationRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ReportGenerationResult(new BilingualMeetingReport(), "{}", "stub"));
    }

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
