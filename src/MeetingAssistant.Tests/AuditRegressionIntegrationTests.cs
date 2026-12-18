using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using MeetingAssistant.Core;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using MeetingAssistant.Wpf.ViewModels;
using MeetingAssistant.Wpf.Views;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

[Collection("WpfSta")]
public sealed class AuditRegressionIntegrationTests : IDisposable
{
    private readonly AppSettings _settings = new()
    {
        DataDirectory = Path.Combine(Path.GetTempPath(), "ma-audit-reg-" + Guid.NewGuid().ToString("N"))
    };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_settings.DataDirectory)) Directory.Delete(_settings.DataDirectory, true); } catch { }
    }

    [Fact]
    public async Task SonioxCoordinator_PreventsDuplicateBilling_ValidatesResumeAndLiveStreamHash_AndDefersAmbiguousCleanup()
    {
        var db = new SqliteMeetingRepository(_settings);
        await db.InitializeAsync();
        var handler = new RecordingSonioxFakeHandler();
        using var http = SonioxAsyncClient.CreateHardenedHttpClient(handler);
        var secrets = new SyntheticSecrets();
        var coord = new SonioxAsyncCoordinator(_settings, secrets, db, new SonioxAsyncClient(http), delay: (_, _) => Task.CompletedTask);

        // 1. Uploaded state reuses RemoteFileId (ZERO POST /v1/files)
        var (mUploaded, tUploaded, optUploaded) = await MakeMeetingAsync(db, "uploaded");
        await SeedPriorJobAsync(db, mUploaded.Id, optUploaded, RemoteJobState.Uploaded);
        handler.Calls.Clear();
        var resUploaded = await coord.ExecuteAsync(mUploaded, [tUploaded], optUploaded);
        Assert.True(resUploaded.Succeeded);
        Assert.DoesNotContain("POST /v1/files", handler.Calls);
        Assert.Contains("POST /v1/transcriptions", handler.Calls);

        // 2. CreatePending blocks with AmbiguousRemoteState and ZERO HTTP calls
        var (mCreatePending, tCreatePending, optCreatePending) = await MakeMeetingAsync(db, "create-pending");
        await SeedPriorJobAsync(db, mCreatePending.Id, optCreatePending, RemoteJobState.CreatePending);
        handler.Calls.Clear();
        var resCreatePending = await coord.ExecuteAsync(mCreatePending, [tCreatePending], optCreatePending);
        Assert.False(resCreatePending.Succeeded);
        Assert.Equal(SonioxAsyncErrorKind.AmbiguousRemoteState, resCreatePending.ErrorKind);
        Assert.Empty(handler.Calls);

        // 3. CancelledLocally with active RemoteTranscriptionId resumes polling (ZERO POST /files, ZERO POST /transcriptions)
        var (mCancelled, tCancelled, optCancelled) = await MakeMeetingAsync(db, "cancelled");
        await SeedPriorJobAsync(db, mCancelled.Id, optCancelled, RemoteJobState.CancelledLocally, remoteTxId: "still-active");
        handler.Calls.Clear();
        var resCancelled = await coord.ExecuteAsync(mCancelled, [tCancelled], optCancelled);
        Assert.True(resCancelled.Succeeded);
        Assert.DoesNotContain("POST /v1/files", handler.Calls);
        Assert.DoesNotContain("POST /v1/transcriptions", handler.Calls);
        Assert.Contains("GET /v1/transcriptions/still-active", handler.Calls);

        // 4. AmbiguousCreate cleanup defers file deletion (ZERO DELETE calls)
        var (mAmbig, _, optAmbig) = await MakeMeetingAsync(db, "ambiguous-create");
        var ambigJob = await SeedPriorJobAsync(db, mAmbig.Id, optAmbig, RemoteJobState.AmbiguousCreate);
        handler.Calls.Clear();
        var cleanupRes = await coord.CleanupRemoteJobAsync(ambigJob.Id);
        Assert.Equal(RemoteCleanupState.Pending, cleanupRes.CleanupState);
        Assert.Empty(handler.Calls);

        // 5. Cross-meeting resume is rejected with ConsentMismatch and ZERO HTTP calls
        var (mA, _, optA) = await MakeMeetingAsync(db, "meeting-a");
        var jobA = await SeedPriorJobAsync(db, mA.Id, optA, RemoteJobState.Uploaded);
        var (mB, tB, optB) = await MakeMeetingAsync(db, "meeting-b");
        handler.Calls.Clear();
        var crossResume = await coord.ResumePendingJobAsync(jobA.Id, mB, tB, optB);
        Assert.False(crossResume.Succeeded);
        Assert.Equal(SonioxAsyncErrorKind.ConsentMismatch, crossResume.ErrorKind);
        Assert.Empty(handler.Calls);

        // 6. TOCTOU: altering local audio file after track input hash was computed is rejected BEFORE upload
        var (mTamper, tTamper, optTamper) = await MakeMeetingAsync(db, "tamper");
        File.AppendAllText(tTamper.LocalAudioPath, "mutated-after-consent");
        handler.Calls.Clear();
        var tamperRes = await coord.ExecuteAsync(mTamper, [tTamper], optTamper);
        Assert.False(tamperRes.Succeeded);
        Assert.Equal(SonioxAsyncErrorKind.ConsentMismatch, tamperRes.ErrorKind);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task VersionRollback_PreservesRedactionsAtomically_AndIdenticalAudioMeetingsKeepIndependentRawCache()
    {
        var db = new SqliteMeetingRepository(_settings);
        await db.InitializeAsync();
        var handler = new RecordingSonioxFakeHandler();
        using var http = SonioxAsyncClient.CreateHardenedHttpClient(handler);
        var secrets = new SyntheticSecrets();
        var coord = new SonioxAsyncCoordinator(_settings, secrets, db, new SonioxAsyncClient(http), delay: (_, _) => Task.CompletedTask);
        var encoder = new MediaFoundationEncoderService(_settings);

        var (m1, _, opt1) = await MakeMeetingAsync(db, "same-audio-1");
        var (m2, _, opt2) = await MakeMeetingAsync(db, "same-audio-2");

        await using var orchestrator = new JobOrchestrator(
            _settings, secrets, db, encoder, null!, new TranscriptPostProcessor(_settings),
            null!, new ReportValidator(), NullLogger<JobOrchestrator>.Instance, null, coord);

        // Run versionA on m1, redact first segment, then run versionB, then rollback to versionA
        handler.TokenText = "SampleVersionA";
        await orchestrator.ProcessOperationAsync(new JobRequest(m1.Id, JobOperationKind.SonioxAsyncTranscribe, "versionA", SonioxOptions: opt1));
        var segA = (await db.GetTranscriptAsync(m1.Id)).Segments[0];
        await db.SetSegmentRedactedAsync(m1.Id, segA.Id, true);

        handler.TokenText = "SampleVersionB";
        await orchestrator.ProcessOperationAsync(new JobRequest(m1.Id, JobOperationKind.SonioxAsyncTranscribe, "versionB", SonioxOptions: opt1));
        var segB = (await db.GetTranscriptAsync(m1.Id)).Segments[0];
        Assert.True(segB.IsRedacted);

        // Rollback to versionA must preserve redaction and original segment ID!
        Assert.True(await db.RollbackToTranscriptRunAsync(m1.Id, "versionA"));
        var restoredA = (await db.GetTranscriptAsync(m1.Id)).Segments[0];
        Assert.Equal(segA.Id, restoredA.Id);
        Assert.True(restoredA.IsRedacted);
        Assert.Equal("[REDACTED]", restoredA.EffectiveText);

        // Run m2 with identical audio bytes -> both m1 and m2 must retain independent raw cache links,
        // and deleting m1 must NOT break m2's raw token lookup or offline regrouping!
        await orchestrator.ProcessOperationAsync(new JobRequest(m2.Id, JobOperationKind.SonioxAsyncTranscribe, "m2-run1", SonioxOptions: opt2));
        Assert.NotNull(await db.GetLatestRawTrackTranscriptCacheAsync(m1.Id, AudioChannelKind.Single, "soniox_async"));
        Assert.NotNull(await db.GetLatestRawTrackTranscriptCacheAsync(m2.Id, AudioChannelKind.Single, "soniox_async"));

        Assert.True(await db.DeleteMeetingAsync(m1.Id, deleteRecordingDirectory: true));
        Assert.NotNull(await db.GetLatestRawTrackTranscriptCacheAsync(m2.Id, AudioChannelKind.Single, "soniox_async"));

        handler.Calls.Clear();
        await orchestrator.ProcessOperationAsync(new JobRequest(m2.Id, JobOperationKind.RegroupSonioxTokens, "m2-regroup"));
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public void WpfOffscreen_ReportPreviewMasking_VoiceProfileUi_AndSelectableSplit_WorkWithZeroBindingErrors()
    {
        SharedWpfSta.Run(VerifyWpfFlowsAsync, TimeSpan.FromSeconds(45));
    }

    private async Task VerifyWpfFlowsAsync()
    {
        _settings.EnableLocalVoiceProfiles = true;
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug());
        services.AddMeetingAssistantCore(_settings);
        services.AddSingleton<ISecretStore>(new SyntheticSecrets());
        services.AddSingleton<IVoiceEmbeddingExtractor>(new StubEmbeddingExtractor());
        services.AddSingleton<MainViewModel>();

        await using var sp = services.BuildServiceProvider();
        var repo = sp.GetRequiredService<IMeetingRepository>();
        await repo.InitializeAsync();

        var meeting = new MeetingRecord
        {
            Title = "Önizleme Testi",
            Status = MeetingStatus.TranscriptReady,
            TranscriptSource = TranscriptSourceMode.AsyncRefined,
            ActiveTranscriptRunId = "run-ui-1"
        };
        await repo.UpsertMeetingAsync(meeting);

        var vpService = sp.GetRequiredService<LocalVoiceProfileService>();
        var sampleSeg = new TranscriptSegment { Id = 1, StartMs = 0, EndMs = 3000, Text = "Merhaba temiz örnek ses kaydı." };
        var sampleWave = Enumerable.Range(0, 16000 * 3).Select(i => (float)(0.2 * Math.Sin(2 * Math.PI * 220 * i / 16000.0))).ToArray();
        var enrolledProfile = await vpService.EnrollProfileAsync("Ece", participantConsent: true, [new VoiceSampleSlice(sampleSeg, sampleWave)]);

        var speaker = new SpeakerRecord
        {
            MeetingId = meeting.Id,
            RawLabel = "diar_ch_1",
            DisplayName = "Konuşmacı 1",
            VoiceProfileId = enrolledProfile.Id,
            SuggestedProfileName = "Ece",
            TotalDurationMs = 8000,
            SegmentCount = 1
        };
        var seg = new TranscriptSegment
        {
            MeetingId = meeting.Id,
            SpeakerId = speaker.Id,
            SourceMode = TranscriptSourceMode.AsyncRefined,
            StartMs = 0,
            EndMs = 8000,
            Text = "Merhaba Ahmet Kaya yarın raporu paylaşacağım."
        };
        await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [speaker], [seg]);

        var bindingErrors = new List<string>();
        var traceListener = new ActionTraceListener(msg => bindingErrors.Add(msg));
        PresentationTraceSources.DataBindingSource.Listeners.Add(traceListener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        MainWindow? window = null;
        try
        {
            var vm = sp.GetRequiredService<MainViewModel>();
            await vm.InitializeAsync();
            for (int i = 0; i < 40 && vm.IsDetailLoading; i++)
                await Task.Delay(25);

            window = new MainWindow(vm)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000
            };
            window.Show();
            vm.NavigateCommand.Execute("Detail");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            // 1. Voice profile suggestion UI visible & accept suggestion updates speaker name
            var spkVm = Assert.Single(vm.ActiveSpeakers);
            Assert.True(spkVm.HasVoiceSuggestion);
            await vm.AcceptVoiceSuggestionCommand.ExecuteAsync(spkVm);
            Assert.Equal("Ece", Assert.Single(vm.ActiveSpeakers).DisplayName);

            // 2. Selectable split position by target word
            vm.SplitTargetWordText = "yarın";
            await vm.SplitSegmentCommand.ExecuteAsync(Assert.Single(vm.Captions));
            Assert.Equal(2, vm.Captions.Count);
            Assert.StartsWith("yarın", vm.Captions[1].OriginalText, StringComparison.OrdinalIgnoreCase);

            // 3. Report preview opens BEFORE any provider call and live-applies personal masking
            await vm.RunOrRefreshAnalysisCommand.ExecuteAsync(null);
            Assert.True(vm.IsReportPreviewVisible);
            Assert.Contains("Ahmet Kaya", vm.ReportPreviewLinesText);

            vm.PersonalMaskTermsText = "Ahmet Kaya";
            Assert.DoesNotContain("Ahmet Kaya", vm.ReportPreviewLinesText);
            Assert.Contains("[REDACTED_NAME_1]", vm.ReportPreviewLinesText);

            vm.CancelReportPreviewCommand.Execute(null);
            Assert.False(vm.IsReportPreviewVisible);
            Assert.Empty(bindingErrors);
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(traceListener);
            window?.Close();
        }
    }

    private async Task<(MeetingRecord Meeting, SonioxAudioTrackInput Track, SonioxAsyncRunOptions Options)> MakeMeetingAsync(
        SqliteMeetingRepository db, string slug)
    {
        var id = slug + "-" + Guid.NewGuid().ToString("N")[..8];
        var dir = Path.Combine(_settings.RecordingsDirectory, id);
        Directory.CreateDirectory(dir);
        var wav = Path.Combine(dir, "clip.wav");
        using (var writer = new WaveFileWriter(wav, new WaveFormat(16000, 16, 1)))
        {
            var samples = new byte[64000];
            for (int i = 0; i < 32000; i++)
                BitConverter.TryWriteBytes(samples.AsSpan(i * 2, 2), (short)(Math.Sin(2 * Math.PI * 440 * i / 16000.0) * 2500));
            writer.Write(samples, 0, samples.Length);
        }
        var track = new RecordedTrackMetadata(AudioChannelKind.Single, "", "", wav, 16000, 1, 16, 0, 32000);
        var m = new MeetingRecord
        {
            Id = id,
            Title = slug,
            CaptureMode = CaptureMode.FileImport,
            PreferredLanguage = "en",
            Status = MeetingStatus.Recorded,
            DurationMs = 2000,
            AudioTracksJson = JsonSerializer.Serialize(new[] { track }),
            PlaybackAudioPath = wav
        };
        await db.UpsertMeetingAsync(m);
        var input = SonioxConsentBuilder.BuildAudioInputs([track], m.DurationMs).Single();
        var fp = SonioxConsentBuilder.ComputeConsentFingerprint(id, [input], "stt-async-v6", ["en"], []);
        var opt = new SonioxAsyncRunOptions(new SonioxConsentApproval(id, fp, DateTimeOffset.UtcNow, "stt-async-v6", ["en"], []));
        return (m, input, opt);
    }

    private static async Task<RemoteJobRecord> SeedPriorJobAsync(
        SqliteMeetingRepository db, string meetingId, SonioxAsyncRunOptions opt, RemoteJobState state, string? remoteTxId = null)
    {
        var job = new RemoteJobRecord
        {
            MeetingId = meetingId,
            RunId = "prior-" + meetingId,
            Channel = AudioChannelKind.Single,
            State = state,
            RemoteFileId = "old-file",
            RemoteTranscriptionId = remoteTxId,
            ClientReferenceId = "ref-" + meetingId,
            ConsentFingerprint = opt.Consent.ConsentFingerprint,
            ModelVersion = "stt-async-v6"
        };
        await db.UpsertRemoteJobAsync(job);
        return job;
    }

    private sealed class SyntheticSecrets : ISecretStore, ISonioxSecretStore
    {
        public ApiSecrets Load() => new("synthetic-openai-key");
        public void Save(ApiSecrets secrets) { }
        public string? LoadSonioxAsyncApiKey() => "synthetic-soniox-key";
        public void SaveSonioxAsyncApiKey(string? apiKey) { }
        public void ClearSonioxAsyncApiKey() { }
        public bool HasSonioxAsyncApiKey() => true;
    }

    private sealed class StubEmbeddingExtractor : IVoiceEmbeddingExtractor
    {
        public string ModelVersion => "stub-v1";
        public bool IsSupported => true;
        public Task<float[]?> ExtractEmbeddingAsync(float[] mono16kSamples, CancellationToken ct = default) =>
            Task.FromResult<float[]?>([0.8f, 0.6f, 0.0f, 0.0f]);
    }

    private sealed class ActionTraceListener(Action<string> onFail) : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message)) onFail(message);
        }
    }

    private sealed class RecordingSonioxFakeHandler : HttpMessageHandler
    {
        public List<string> Calls { get; } = new();
        public string TokenText { get; set; } = "Synthetic";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var p = req.RequestUri!.AbsolutePath;
            Calls.Add($"{req.Method} {p}");
            string body = req.Method == HttpMethod.Post
                ? JsonSerializer.Serialize(new { id = "tmp-" + Guid.NewGuid().ToString("N")[..8] })
                : p.EndsWith("/transcript", StringComparison.Ordinal)
                    ? JsonSerializer.Serialize(new
                    {
                        tokens = new[]
                        {
                            new { text = TokenText, speaker = "1", start_ms = 100, end_ms = 1500, language = "en", confidence = 0.95 }
                        }
                    })
                    : "{\"status\":\"completed\"}";
            return Task.FromResult(new HttpResponseMessage(req.Method == HttpMethod.Delete ? HttpStatusCode.NoContent : HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
