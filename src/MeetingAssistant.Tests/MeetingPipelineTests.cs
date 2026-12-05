using System.Diagnostics;
using System.Net;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class MeetingPipelineTests : IAsyncLifetime
{
    private readonly AppSettings _settings = new() { DataDirectory = Path.Combine(Path.GetTempPath(), $"ma-pipeline-{Guid.NewGuid():N}") };
    private readonly TestSecrets _secrets = new();
    private SqliteMeetingRepository _repository = null!;

    public async Task InitializeAsync()
    {
        _repository = new SqliteMeetingRepository(_settings);
        await _repository.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_settings.DataDirectory, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task FinalTranscriptReplacesLiveViewAndCanBeReportedWithOnlyAnOpenAiKey()
    {
        var meeting = await CreateImportedMeetingAsync();
        await AddLiveCaptionAsync(meeting.Id);
        var stt = new TestTranscriber();
        var report = new TestReportProvider { Fail = true };
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        var stored = (await _repository.GetMeetingAsync(meeting.Id))!;
        Assert.Equal(MeetingStatus.TranscriptReady, stored.Status);
        Assert.NotNull(stored.ErrorMessage);
        Assert.Equal(TranscriptSourceMode.AsyncRefined, stored.TranscriptSource);
        var transcript = await _repository.GetTranscriptAsync(meeting.Id);
        Assert.All(transcript.Segments, segment => Assert.Equal(TranscriptSourceMode.AsyncRefined, segment.SourceMode));
        Assert.DoesNotContain(transcript.Segments, segment => segment.Text == "Canlı taslak");
        Assert.DoesNotContain(transcript.Speakers, speaker => speaker.DisplayName == "Canlı katılımcı");
        var objection = Assert.Single(transcript.Segments, segment => segment.Text == "Hayır, onaylamıyorum.");
        Assert.Contains(report.Request!.ActiveSegments, segment => segment.Id == objection.Id);

        await _repository.SetSegmentExcludedAsync(meeting.Id, objection.Id, excluded: true);
        _secrets.Value = new ApiSecrets(null, "test-report-key");
        report.Fail = false;
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(MeetingStatus.Completed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(1, stt.Uploads);
        Assert.Equal(2, report.Calls);
        Assert.DoesNotContain(report.Request!.ActiveSegments, segment => segment.Id == objection.Id);
        transcript = await _repository.GetTranscriptAsync(meeting.Id);
        Assert.True(Assert.Single(transcript.Segments, segment => segment.Id == objection.Id).IsExcludedFromReport);
        var markdown = new ReportExporter().BuildMarkdown(meeting, null, transcript.Speakers, transcript.Segments);
        Assert.Contains("Hayır, onaylamıyorum.", markdown);
        Assert.Contains("rapor dışı / excluded", markdown);
    }

    [Fact]
    public async Task EmptyFinalTranscriptStaysEmptyEvenIfThereWereLiveCaptions()
    {
        var meeting = await CreateImportedMeetingAsync();
        await AddLiveCaptionAsync(meeting.Id);
        var stt = new TestTranscriber { Tokens = Array.Empty<AsyncSttToken>() };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Empty(await _repository.GetSegmentsAsync(meeting.Id));
        Assert.Equal(MeetingStatus.NoSpeech, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(0, report.Calls);
        Assert.Equal(1, stt.Uploads);
    }

    [Fact]
    public async Task CloudCleanupFailureIsRetryableAfterDurableResultWithoutASecondUpload()
    {
        var meeting = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber
        {
            FailFileDeletion = true,
            BeforeDelete = async () => Assert.NotNull(await _repository.GetTrackTranscriptAsync(meeting.Id, AudioChannelKind.Single))
        };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        var stored = (await _repository.GetMeetingAsync(meeting.Id))!;
        var job = Assert.Single(JsonSerializer.Deserialize<List<ExternalTrackJobRef>>(stored.ExternalJobsJson)!);
        Assert.True(job.RemoteJobDeleted);
        Assert.False(job.RemoteFileDeleted);
        Assert.Equal(MeetingStatus.Completed, stored.Status);
        Assert.Contains(await _repository.GetRecoverableMeetingsAsync(), m => m.Id == meeting.Id);

        stt.FailFileDeletion = false;
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        stored = (await _repository.GetMeetingAsync(meeting.Id))!;
        job = Assert.Single(JsonSerializer.Deserialize<List<ExternalTrackJobRef>>(stored.ExternalJobsJson)!);
        Assert.True(job.RemoteFileDeleted);
        Assert.Equal(2, stt.FileDeletionAttempts);
        Assert.Equal(1, stt.Uploads);
        Assert.Equal(1, report.Calls);
        Assert.DoesNotContain(await _repository.GetRecoverableMeetingsAsync(), m => m.Id == meeting.Id);
    }

    [Fact]
    public async Task SonioxDeleteTreatsAbsentResourceAsCleanAndPropagatesTemporaryFailure()
    {
        using var client = new HttpClient(new DeleteResponses());
        var provider = new SonioxAsyncV6Provider(client, _settings, _secrets, NullLogger<SonioxAsyncV6Provider>.Instance);

        await provider.DeleteRemoteTranscriptionAsync("missing");
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => provider.DeleteRemoteFileAsync("busy"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
    }

    [Fact]
    public async Task ManualReportCanExcludeBackgroundSpeechBeforeSendingText()
    {
        _settings.AutoGenerateReport = false;
        var meeting = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber();
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id);

        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(0, report.Calls);
        var speaker = Assert.Single(await _repository.GetSpeakersAsync(meeting.Id), s => s.NeedsReview);
        await _repository.SetSpeakerFilteredAsync(speaker.Id, true);

        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(1, report.Calls);
        Assert.DoesNotContain(report.Request!.ActiveSpeakers, s => s.Id == speaker.Id);
        Assert.Equal(1, stt.Uploads);
    }

    [Fact]
    public async Task DualChannelRetryUsesThePersistedResultAndDoesNotUploadEitherTrackAgain()
    {
        var meeting = new MeetingRecord { Status = MeetingStatus.Recorded };
        var tracks = new List<RecordedTrackMetadata>();
        foreach (var channel in new[] { AudioChannelKind.RemoteLoopback, AudioChannelKind.LocalMic })
        {
            var encoded = CreateEncodedFixture(meeting.Id, channel.ToString());
            tracks.Add(new RecordedTrackMetadata(channel, "", "", encoded, 44100, 1, 16, 0, 0));
        }
        meeting.AudioTracksJson = JsonSerializer.Serialize(tracks);
        await _repository.UpsertMeetingAsync(meeting);
        var stt = new TestTranscriber { FailFetchFor = "file-2-job" };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(MeetingStatus.Failed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.NotNull(await _repository.GetTrackTranscriptAsync(meeting.Id, AudioChannelKind.RemoteLoopback));
        Assert.Null(await _repository.GetTrackTranscriptAsync(meeting.Id, AudioChannelKind.LocalMic));
        Assert.Equal(0, report.Calls);

        stt.FailFetchFor = null;
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(MeetingStatus.Completed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(2, stt.Uploads);
        Assert.Equal(1, stt.Fetched.Count(id => id == "file-1-job"));
        Assert.Equal(2, stt.Fetched.Count(id => id == "file-2-job"));
        Assert.Contains(report.Request!.ActiveSpeakers, speaker => speaker.RawLabel == "local_user");
    }

    [Fact]
    public async Task LiveRecordingIsRecoveredFromPcmWithoutCloudCredentials()
    {
        _secrets.Value = new ApiSecrets(null, null);
        var meeting = new MeetingRecord();
        await _repository.UpsertMeetingAsync(meeting);
        var folder = Path.Combine(_settings.RecordingsDirectory, meeting.Id);
        long start = Stopwatch.GetTimestamp();
        await using (var writer = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, Path.Combine(folder, "remote.pcm"), start))
        {
            Assert.True(writer.TryEnqueue(new AudioChunk(AudioChannelKind.RemoteLoopback,
                new byte[3200], start + Stopwatch.Frequency / 10, 0, 0.1f)));
            await writer.CompleteAsync();
        }

        var stt = new TestTranscriber();
        await using var pipeline = CreatePipeline(stt, new TestReportProvider());
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pipeline.ProgressChanged += (_, update) =>
        {
            if (update.MeetingId == meeting.Id && update.Status == MeetingStatus.Recorded)
                saved.TrySetResult();
        };
        await pipeline.RecoverPendingJobsAsync();
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stored = (await _repository.GetMeetingAsync(meeting.Id))!;
        Assert.Equal(MeetingStatus.Recorded, stored.Status);
        Assert.Equal(100, stored.DurationMs);
        var track = Assert.Single(JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(stored.AudioTracksJson)!);
        Assert.True(File.Exists(track.PcmPath));
        Assert.Equal(0, stt.Uploads);
    }

    [Fact]
    public async Task LocalAndRemoteWritersKeepTheSameTimeWhenCaptureStartsLate()
    {
        long start = Stopwatch.GetTimestamp();
        long end = start + 7 * Stopwatch.Frequency / 10;
        var block = Enumerable.Repeat((byte)16, 3200).ToArray();
        await using var remote = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, Path.Combine(_settings.DataDirectory, "remote.pcm"), start);
        await using var local = new CrashSafePcmWriter(AudioChannelKind.LocalMic, Path.Combine(_settings.DataDirectory, "local.pcm"), start);
        Assert.True(remote.TryEnqueue(new AudioChunk(AudioChannelKind.RemoteLoopback, block, end, 0, .2f)));
        Assert.True(local.TryEnqueue(new AudioChunk(AudioChannelKind.LocalMic, block, end, 0, .2f)));
        var remoteTrack = await remote.CompleteAsync();
        var localTrack = await local.CompleteAsync();

        Assert.Equal(remoteTrack.TotalSamplesWritten, localTrack.TotalSamplesWritten);
        var localBytes = await File.ReadAllBytesAsync(localTrack.PcmPath);
        Assert.InRange(Array.IndexOf(localBytes, (byte)16), 19_198, 19_200);
    }

    [Fact]
    public async Task LegacyDatabaseRestoresShortSpeakersAndSelectsTheSavedFinalTranscript()
    {
        var meeting = await CreateImportedMeetingAsync();
        await AddLiveCaptionAsync(meeting.Id);
        var stt = new TestTranscriber();
        await using var pipeline = CreatePipeline(stt, new TestReportProvider());
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        var shortSpeaker = Assert.Single(await _repository.GetSpeakersAsync(meeting.Id), speaker => speaker.NeedsReview);
        await _repository.SetSpeakerFilteredAsync(shortSpeaker.Id, true);

        await using (var connection = new SqliteConnection($"Data Source={_settings.DatabasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                ALTER TABLE meetings DROP COLUMN transcript_source;
                ALTER TABLE speakers DROP COLUMN needs_review;
                ALTER TABLE transcript_segments DROP COLUMN excluded_from_report;
                """;
            await command.ExecuteNonQueryAsync();
        }

        await _repository.InitializeAsync();
        var restored = await _repository.GetTranscriptAsync(meeting.Id);
        var restoredSpeaker = Assert.Single(restored.Speakers, speaker => speaker.Id == shortSpeaker.Id);
        Assert.True(restoredSpeaker.NeedsReview);
        Assert.False(restoredSpeaker.IsFiltered);
        Assert.All(restored.Segments, segment => Assert.Equal(TranscriptSourceMode.AsyncRefined, segment.SourceMode));
    }

    [Fact]
    public void ImportedWavIsEncodedAndItsDurationIsKept()
    {
        string source = Path.Combine(_settings.DataDirectory, "sample.wav");
        string encoded = Path.Combine(_settings.DataDirectory, "sample.m4a");
        byte[] samples = new byte[16000 * 2 * 2];
        using (var writer = new WaveFileWriter(source, new WaveFormat(16000, 16, 1)))
            writer.Write(samples, 0, samples.Length);

        var duration = new MediaFoundationEncoderService(_settings).NormalizeImportedMediaToM4a(source, encoded);
        using var reader = new MediaFoundationReader(encoded);
        Assert.Equal(TimeSpan.FromSeconds(2), duration);
        Assert.InRange(reader.TotalTime.TotalSeconds, 1.9, 2.2);
    }

    private JobOrchestrator CreatePipeline(TestTranscriber stt, TestReportProvider report) =>
        new(_settings, _secrets, _repository, new MediaFoundationEncoderService(_settings), stt,
            new TranscriptPostProcessor(_settings), report, new ReportValidator(), NullLogger<JobOrchestrator>.Instance);

    private async Task<MeetingRecord> CreateImportedMeetingAsync()
    {
        var meeting = new MeetingRecord { CaptureMode = CaptureMode.FileImport, Status = MeetingStatus.Recorded };
        string encoded = CreateEncodedFixture(meeting.Id, "imported");
        meeting.AudioTracksJson = JsonSerializer.Serialize(new[]
        {
            new RecordedTrackMetadata(AudioChannelKind.Single, "", "", encoded, 44100, 1, 16, 0, 0)
        });
        await _repository.UpsertMeetingAsync(meeting);
        return meeting;
    }

    private string CreateEncodedFixture(string meetingId, string name)
    {
        var directory = Path.Combine(_settings.RecordingsDirectory, meetingId);
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, name + ".wav");
        using (var wave = new WaveFileWriter(source, new WaveFormat(16000, 16, 1)))
            wave.Write(new byte[32000], 0, 32000);
        var encoded = Path.Combine(directory, name + ".m4a");
        new MediaFoundationEncoderService(_settings).NormalizeImportedMediaToM4a(source, encoded);
        return encoded;
    }

    [Fact]
    public async Task LegacyAutomaticSettingCannotAuthorizeAnalysis()
    {
        _settings.AutoGenerateReport = true;
        var meeting = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber(); var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(0, report.Calls);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(1, report.Calls);
    }

    [Fact]
    public async Task StartupRecoveryNeverInvokesProvidersAndRetainsCompletedReports()
    {
        var meeting = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber(); var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        await _repository.UpdateMeetingStatusAsync(meeting.Id, MeetingStatus.Transcribing);
        await pipeline.RecoverPendingJobsAsync();
        Assert.Equal(MeetingStatus.Recorded, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(0, stt.Uploads); Assert.Equal(0, report.Calls);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        var saved = await _repository.GetLatestReportAsync(meeting.Id);
        await _repository.UpdateMeetingStatusAsync(meeting.Id, MeetingStatus.Summarizing);
        await pipeline.RecoverPendingJobsAsync();
        Assert.Equal(saved!.ReportJson, (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson);
        Assert.Equal(1, report.Calls);
    }

    [Fact]
    public async Task InvalidMediaNeverReachesProvider()
    {
        var meeting = await CreateImportedMeetingAsync();
        var track = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson)![0];
        await File.WriteAllBytesAsync(track.EncodedM4aPath!, new byte[] { 1, 2 });
        var stt = new TestTranscriber(); var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(0, stt.Uploads); Assert.Equal(0, report.Calls);
        Assert.Equal(MeetingStatus.Failed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
    }

    [Fact]
    public async Task ConcurrentRequestsDoNotDuplicateTranscriptionAndCancellationReleasesGuard()
    {
        var meeting = await CreateImportedMeetingAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stt = new TestTranscriber { BeforeUpload = async ct => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); } };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        using var cancellation = new CancellationTokenSource();
        var running = pipeline.ProcessMeetingAsync(meeting.Id, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pipeline.EnqueueMeeting(meeting.Id));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => pipeline.ProcessMeetingAsync(meeting.Id)));
        Assert.Equal(0, stt.Uploads); Assert.Equal(0, report.Calls);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        stt.BeforeUpload = _ => Task.CompletedTask;
        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(1, stt.Uploads); Assert.Equal(0, report.Calls);
    }

    [Fact]
    public async Task ReopeningDatabaseRecoversInterruptedRecordingWithoutChangingExistingMeeting()
    {
        var complete = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber(); var report = new TestReportProvider();
        await using (var first = CreatePipeline(stt, report))
            await first.ProcessMeetingAsync(complete.Id, requestReport: true);
        var interrupted = new MeetingRecord { Title = "Interrupted fixture" };
        await _repository.UpsertMeetingAsync(interrupted);
        string folder = Path.Combine(_settings.RecordingsDirectory, interrupted.Id);
        await using (var writer = new CrashSafePcmWriter(AudioChannelKind.Single, Path.Combine(folder, "single.pcm"), 0, enableSilenceGapFill: false))
            Assert.True(writer.TryEnqueue(new(AudioChannelKind.Single, new byte[3200], 0, 0, 0)));
        _repository = new SqliteMeetingRepository(_settings);
        await _repository.InitializeAsync();
        await using var restart = CreatePipeline(stt, report);
        await restart.RecoverPendingJobsAsync();
        var recovered = (await _repository.GetMeetingAsync(interrupted.Id))!;
        Assert.Equal(MeetingStatus.Recorded, recovered.Status);
        Assert.Equal(100, recovered.DurationMs);
        var track = Assert.Single(JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(recovered.AudioTracksJson)!);
        AudioIntegrity.ValidatePcm(track);
        Assert.Equal(MeetingStatus.Completed, (await _repository.GetMeetingAsync(complete.Id))!.Status);
        Assert.NotNull(await _repository.GetLatestReportAsync(complete.Id));
        Assert.Equal(1, stt.Uploads); Assert.Equal(1, report.Calls);
    }

    [Fact]
    public async Task TenPendingAnalysisRequestsShareOneProviderCallAndReuseSavedReport()
    {
        var meeting = await CreateImportedMeetingAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var report = new TestReportProvider { BeforeGenerate = async ct => { entered.TrySetResult(); await release.Task.WaitAsync(ct); } };
        await using var pipeline = CreatePipeline(new TestTranscriber(), report);
        var running = pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true)));
            Assert.False(pipeline.EnqueueMeeting(meeting.Id, requestReport: true));
            Assert.Equal(1, report.Calls);
        }
        finally { release.TrySetResult(); }
        await running;
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        Assert.Equal(1, report.Calls);
    }

    [Fact]
    public void ImportRejectsUnsupportedMissingAndExistingDestinations()
    {
        var encoder = new MediaFoundationEncoderService(_settings);
        string output = Path.Combine(_settings.DataDirectory, "existing.m4a");
        File.WriteAllBytes(output, [7, 8]);
        Assert.Throws<IOException>(() => encoder.NormalizeImportedMediaToM4a("missing.wav", output));
        Assert.Throws<NotSupportedException>(() => encoder.NormalizeImportedMediaToM4a("unsupported.ogg", output + ".new"));
        Assert.ThrowsAny<Exception>(() => encoder.NormalizeImportedMediaToM4a("missing.wav", output + ".new"));
        Assert.Equal(new byte[] { 7, 8 }, File.ReadAllBytes(output));
    }

    [Fact]
    public async Task LiveStopDrainsFinalCaptionsAndDisposesEveryStreamAfterDisconnectFailure()
    {
        var meeting = new MeetingRecord { CaptureMode = CaptureMode.DualLoopbackAndMic };
        await _repository.UpsertMeetingAsync(meeting);
        var clients = new[] { new FakeLive { FailDisconnect = true }, new FakeLive() };
        int index = 0;
        using var vad = new SileroVadProcessor((string?)null);
        await using var live = new LiveSessionCoordinator(_settings, _repository, () => clients[index++], vad,
            NullLogger<LiveSessionCoordinator>.Instance);
        await live.StartAsync(meeting, null);
        clients[0].EmitFinal();
        await live.StopAsync();
        Assert.All(clients, client => Assert.True(client.Disposed));
        Assert.Contains(await _repository.GetSegmentsAsync(meeting.Id), segment => segment.Text == "Synthetic final caption");
    }

    private sealed class FakeLive : IRealtimeTranslationProvider
    {
        public bool FailDisconnect, Disposed;
        private AudioChannelKind _channel;
        public RealtimeConnectionState ConnectionState => RealtimeConnectionState.Connected;
        public event EventHandler<RealtimeTokenBatch>? TokenBatchReceived;
        public event EventHandler<RealtimeConnectionState>? ConnectionStateChanged { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public Task ConnectAsync(RealtimeSessionOptions options, CancellationToken ct = default) { _channel = options.Channel; return Task.CompletedTask; }
        public void EmitFinal() => TokenBatchReceived?.Invoke(this, new(_channel,
            [new("Synthetic final caption", true, TranslationTokenStatus.Original, "en", "1", 0, 1000, false)], true));
        public Task SendAudioAsync(ReadOnlyMemory<byte> audio, CancellationToken ct = default) => Task.CompletedTask;
        public Task SendFinalizeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SendKeepAliveAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => FailDisconnect ? Task.FromException(new IOException("Synthetic disconnect failure")) : Task.CompletedTask;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private async Task AddLiveCaptionAsync(string meetingId)
    {
        var live = new SpeakerRecord { MeetingId = meetingId, DisplayName = "Canlı katılımcı" };
        await _repository.InsertRealtimeSegmentAsync(live, new TranscriptSegment
        {
            MeetingId = meetingId, SpeakerId = live.Id, SourceMode = TranscriptSourceMode.Realtime, Text = "Canlı taslak", EndMs = 500
        }, null);
    }

    private sealed class TestSecrets : ISecretStore
    {
        public ApiSecrets Value { get; set; } = new("test-stt-key", "test-report-key");
        public ApiSecrets Load() => Value;
        public void Save(ApiSecrets secrets) => Value = secrets;
    }

    private sealed class TestReportProvider : IReportProvider
    {
        public string ModelName => "test-report";
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public ReportGenerationRequest? Request { get; private set; }

        public Func<CancellationToken, Task> BeforeGenerate { get; set; } = _ => Task.CompletedTask;
        public async Task<ReportGenerationResult> GenerateBilingualReportAsync(ReportGenerationRequest request, CancellationToken ct = default)
        {
            Request = request;
            Calls++;
            await BeforeGenerate(ct);
            if (Fail)
                throw new InvalidOperationException("Test report service unavailable.");
            return new ReportGenerationResult(new BilingualMeetingReport(), "{}", ModelName);
        }
    }

    private sealed class DeleteResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            var status = path switch
            {
                "/v1/transcriptions/missing" => HttpStatusCode.NotFound,
                "/v1/files/busy" => HttpStatusCode.ServiceUnavailable,
                _ => throw new InvalidOperationException(path)
            };
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class TestTranscriber : IAsyncSttProvider
    {
        public string ProviderName => "test-stt";
        public int Uploads { get; private set; }
        public int FileDeletionAttempts { get; private set; }
        public bool FailFileDeletion { get; set; }
        public string? FailFetchFor { get; set; }
        public List<string> Fetched { get; } = new();
        public Func<Task> BeforeDelete { get; init; } = () => Task.CompletedTask;
        public IReadOnlyList<AsyncSttToken> Tokens { get; init; } = new[]
        {
            new AsyncSttToken("Raporu cuma gönderelim.", 100, 10_000, "1", "tr", 1),
            new AsyncSttToken("Hayır, onaylamıyorum.", 10_100, 11_200, "2", "tr", 1)
        };

        public Func<CancellationToken, Task> BeforeUpload { get; set; } = _ => Task.CompletedTask;
        public async Task<string> UploadAudioAsync(string path, CancellationToken ct = default)
        {
            await BeforeUpload(ct);
            ct.ThrowIfCancellationRequested();
            return $"file-{++Uploads}";
        }

        public Task<string> StartTranscriptionJobAsync(string externalFileId, AsyncSttOptions options, CancellationToken ct = default) =>
            Task.FromResult($"{externalFileId}-job");

        public Task<AsyncSttJobState> GetJobStatusAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(new AsyncSttJobState(id, AsyncSttJobStatus.Completed, null));

        public Task<AsyncSttTranscriptResult> FetchTranscriptAsync(string id, CancellationToken ct = default)
        {
            Fetched.Add(id);
            if (id == FailFetchFor)
                throw new HttpRequestException("Test transcript fetch failed", null, HttpStatusCode.BadGateway);
            return Task.FromResult(new AsyncSttTranscriptResult(id, Tokens));
        }

        public async Task DeleteRemoteFileAsync(string id, CancellationToken ct = default)
        {
            await BeforeDelete();
            FileDeletionAttempts++;
            if (FailFileDeletion)
                throw new HttpRequestException("Test file deletion failed", null, HttpStatusCode.ServiceUnavailable);
        }

        public Task DeleteRemoteTranscriptionAsync(string id, CancellationToken ct = default) => BeforeDelete();
    }
}
