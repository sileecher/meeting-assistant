using System.Diagnostics;
using System.Net;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Localization;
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
        _secrets.Value = new ApiSecrets("test-report-key");
        report.Fail = false;
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(MeetingStatus.Completed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(1, stt.Calls);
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
        Assert.Equal(1, stt.Calls);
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
        Assert.Equal(1, stt.Calls);
    }

    [Fact]
    public async Task LiveRecordingIsRecoveredFromPcmWithoutCloudCredentials()
    {
        _secrets.Value = new ApiSecrets(null);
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
        Assert.Equal(0, stt.Calls);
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

    private JobOrchestrator CreatePipeline(IAsyncSttProvider stt, IReportProvider report) =>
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
        Assert.Equal(0, stt.Calls); Assert.Equal(0, report.Calls);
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
        Assert.Equal(0, stt.Calls); Assert.Equal(0, report.Calls);
        Assert.Equal(MeetingStatus.Failed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
    }

    [Fact]
    public async Task ConcurrentRequestsDoNotDuplicateTranscriptionAndCancellationReleasesGuard()
    {
        var meeting = await CreateImportedMeetingAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stt = new TestTranscriber { BeforeTranscribe = async ct => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); } };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        using var cancellation = new CancellationTokenSource();
        var running = pipeline.ProcessMeetingAsync(meeting.Id, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pipeline.EnqueueMeeting(meeting.Id));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => pipeline.ProcessMeetingAsync(meeting.Id)));
        Assert.Equal(0, stt.Calls); Assert.Equal(0, report.Calls);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        stt.BeforeTranscribe = _ => Task.CompletedTask;
        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(1, stt.Calls); Assert.Equal(2, stt.Attempts); Assert.Equal(0, report.Calls);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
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
        Assert.Equal(1, stt.Calls); Assert.Equal(1, report.Calls);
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

    private async Task AddLiveCaptionAsync(string meetingId)
    {
        var live = new SpeakerRecord { MeetingId = meetingId, DisplayName = "Canlı katılımcı" };
        await _repository.InsertRealtimeSegmentAsync(live, new TranscriptSegment
        {
            MeetingId = meetingId, SpeakerId = live.Id, SourceMode = TranscriptSourceMode.Realtime, Text = "Canlı taslak", EndMs = 500
        }, null);
    }

    [Fact]
    public async Task FailedJobCannotPersistATranscriptOrEraseAnExistingReport()
    {
        var meeting = await CreateImportedMeetingAsync();
        await _repository.SaveReportAsync(new() { MeetingId = meeting.Id, ReportJson = "{\"retained\":true}" });
        var stt = new TestTranscriber { Fail = true };
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(MeetingStatus.Failed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Null(await _repository.GetTrackTranscriptAsync(meeting.Id, AudioChannelKind.Single));
        Assert.Equal("{\"retained\":true}", (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson);
        Assert.Equal(0, report.Calls);
    }

    [Theory]
    [InlineData("budget")]
    [InlineData("malformed")]
    [InlineData("timeout")]
    public async Task IntegratedAiFailurePreservesCanonicalIdsAndPreviousReport(string failure)
    {
        var meeting = await CreateImportedMeetingAsync();
        var stt = new TestTranscriber();
        var handler = new AnalysisFailureHandler(failure);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        var options = new AnalysisProviderOptions
        {
            Budget = failure == "budget" ? new TokenBudgetOptions(InputLimit: 1) : new(),
            MaximumRateLimitRetries = 0
        };
        var ai = new OpenAiGpt54MiniProvider(http, _settings, _secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance, options);
        await using var pipeline = CreatePipeline(stt, ai);
        await pipeline.ProcessMeetingAsync(meeting.Id);
        var before = await _repository.GetTranscriptAsync(meeting.Id);
        await _repository.SaveReportAsync(new() { MeetingId = meeting.Id, ReportJson = "{\"original\":true}", InputFingerprint = "old-version" });
        Assert.Equal(0, handler.Calls);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        var after = await _repository.GetTranscriptAsync(meeting.Id);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        Assert.Equal("{\"original\":true}", (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(failure == "budget" ? 0 : 1, handler.Calls);
        Assert.Equal(1, stt.Calls); Assert.Equal(1, stt.Calls);
        var request = ReportGenerationRequest.FromTranscript(meeting, after.Speakers, after.Segments);
        Assert.All(after.Segments, segment => Assert.Contains(segment.Id.ToString(), TranscriptPreparation.Prepare(request).Json));
    }

    private sealed class AnalysisFailureHandler(string failure) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (failure == "timeout") await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"{}\"}}]}") };
        }
    }

    private sealed class TestSecrets : ISecretStore
    {
        public ApiSecrets Value { get; set; } = new("test-report-key");
        public ApiSecrets Load() => Value;
        public void Save(ApiSecrets secrets) => Value = secrets;
    }

    [Fact]
    public async Task InterruptedLegacyMetadataDoesNotAuthorizeRemoteWorkOrBlockLocalRetry()
    {
        var meeting = await CreateImportedMeetingAsync();
        meeting.SttProvider = "soniox_v6";
        meeting.Status = MeetingStatus.Transcribing;
        meeting.ExternalJobsJson = "[{\"Channel\":2,\"ExternalJobId\":\"historical-job\",\"CreationPending\":true}]";
        await _repository.UpsertMeetingAsync(meeting);
        var stt = new TestTranscriber(); var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);
        await pipeline.RecoverPendingJobsAsync();
        Assert.Equal(0, stt.Calls); Assert.Equal(0, report.Calls);
        Assert.Equal(meeting.ExternalJobsJson, (await _repository.GetMeetingAsync(meeting.Id))!.ExternalJobsJson);
        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(1, stt.Calls); Assert.Equal(0, report.Calls);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(meeting.ExternalJobsJson, (await _repository.GetMeetingAsync(meeting.Id))!.ExternalJobsJson);
    }

    [Fact]
    public async Task ManualSpeakerAssignmentPreservesEvidenceAndReportsAndCanSplitUnknownSource()
    {
        var meeting = await CreateImportedMeetingAsync();
        await using var pipeline = CreatePipeline(new TestTranscriber(), new TestReportProvider());
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);
        var before = await _repository.GetTranscriptAsync(meeting.Id);
        var segment = before.Segments[0];
        var savedReport = (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson;
        await _repository.SetSegmentExcludedAsync(meeting.Id, segment.Id, true);
        await _repository.AssignSegmentSpeakerAsync(meeting.Id, segment.Id, "Manual participant");
        var after = await _repository.GetTranscriptAsync(meeting.Id);
        var assigned = Assert.Single(after.Segments, s => s.Id == segment.Id);
        Assert.Equal(segment.Text, assigned.Text); Assert.Equal(segment.StartMs, assigned.StartMs);
        Assert.Equal(segment.EndMs, assigned.EndMs); Assert.True(assigned.IsExcludedFromReport);
        Assert.Equal("Manual participant", Assert.Single(after.Speakers, s => s.Id == assigned.SpeakerId).DisplayName);
        Assert.Equal(savedReport, (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AssignSegmentSpeakerAsync("other-meeting", segment.Id, "Bad target"));
        Assert.Equal(assigned.SpeakerId, Assert.Single((await _repository.GetTranscriptAsync(meeting.Id)).Segments, s => s.Id == segment.Id).SpeakerId);
    }

    [Fact]
    public async Task UserCanCancelActiveLocalWorkAndExplicitlyRetry()
    {
        var meeting = await CreateImportedMeetingAsync(); var entered = new TaskCompletionSource();
        var stt = new TestTranscriber { BeforeTranscribe = async ct => { entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); } };
        await using var pipeline = CreatePipeline(stt, new TestReportProvider());
        var work = pipeline.ProcessMeetingAsync(meeting.Id); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(pipeline.CancelMeeting(meeting.Id)); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        Assert.Equal(MeetingStatus.Recorded, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        stt.BeforeTranscribe = _ => Task.CompletedTask; await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
    }

    [Fact]
    public async Task DualChannelRetryUsesPersistedTrackResultWithoutRetranscribingCompletedChannel()
    {
        var meeting = new MeetingRecord { CaptureMode = CaptureMode.DualLoopbackAndMic, Status = MeetingStatus.Recorded };
        string remoteM4a = CreateEncodedFixture(meeting.Id, "remote");
        string localM4a = CreateEncodedFixture(meeting.Id, "local");
        meeting.AudioTracksJson = JsonSerializer.Serialize(new[]
        {
            new RecordedTrackMetadata(AudioChannelKind.RemoteLoopback, "", "", remoteM4a, 16000, 1, 16, 0, 16000),
            new RecordedTrackMetadata(AudioChannelKind.LocalMic, "", "", localM4a, 16000, 1, 16, 0, 16000)
        });
        await _repository.UpsertMeetingAsync(meeting);

        int remoteCalls = 0, localAttempts = 0;
        var stt = new PerChannelTranscriber((channel, _) =>
        {
            if (channel == AudioChannelKind.RemoteLoopback)
            {
                remoteCalls++;
                return new AsyncSttTranscriptResult("local", new[] { new AsyncSttToken("Uzaktan konuşma.", 0, 2000, null, "tr", 0.9) });
            }
            localAttempts++;
            if (localAttempts == 1)
                throw new InvalidOperationException("Temporary local mic failure");
            return new AsyncSttTranscriptResult("local", new[] { new AsyncSttToken("Yerel yanıt.", 2500, 4500, null, "tr", 0.9) });
        });
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(MeetingStatus.Failed, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(1, remoteCalls);
        Assert.Equal(1, localAttempts);
        Assert.NotNull(await _repository.GetTrackTranscriptAsync(meeting.Id, AudioChannelKind.RemoteLoopback));

        await pipeline.ProcessMeetingAsync(meeting.Id);
        Assert.Equal(MeetingStatus.TranscriptReady, (await _repository.GetMeetingAsync(meeting.Id))!.Status);
        Assert.Equal(1, remoteCalls);
        Assert.Equal(2, localAttempts);
        Assert.Equal(0, report.Calls);
        Assert.Equal(2, (await _repository.GetSegmentsAsync(meeting.Id)).Count);
    }

    [Fact]
    public async Task CompletedLegacySonioxMeeting_PreservesTranscriptSpeakersAudioAndReportWithoutRetranscription()
    {
        var meeting = new MeetingRecord
        {
            CaptureMode = CaptureMode.FileImport,
            SttProvider = "soniox_v6",
            Status = MeetingStatus.Completed,
            TranscriptSource = TranscriptSourceMode.AsyncRefined,
            ExternalJobsJson = "[{\"Channel\":0,\"ExternalFileId\":\"legacy-file\",\"ExternalJobId\":\"legacy-job\",\"Completed\":true,\"RemoteFileDeleted\":true,\"RemoteJobDeleted\":true}]"
        };
        string encoded = CreateEncodedFixture(meeting.Id, "legacy-imported");
        meeting.AudioTracksJson = JsonSerializer.Serialize(new[]
        {
            new RecordedTrackMetadata(AudioChannelKind.Single, "", "", encoded, 44100, 1, 16, 0, 0)
        });
        await _repository.UpsertMeetingAsync(meeting);

        var speaker = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "Arşiv Katılımcı", RawLabel = "speaker_1", TotalDurationMs = 9000, SegmentCount = 1 };
        var segment = new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = speaker.Id, SourceMode = TranscriptSourceMode.AsyncRefined, Text = "Geçmiş toplantı kaydı korundu.", StartMs = 500, EndMs = 9500 };
        await _repository.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, new[] { speaker }, new[] { segment });
        await _repository.UpdateMeetingStatusAsync(meeting.Id, MeetingStatus.Completed);

        var storedTranscript = await _repository.GetTranscriptAsync(meeting.Id);
        var segId = Assert.Single(storedTranscript.Segments).Id;
        var validator = new ReportValidator();
        var request = ReportGenerationRequest.FromTranscript(meeting, storedTranscript.Speakers, storedTranscript.Segments);
        var fp = validator.ComputeInputFingerprint(request);
        await _repository.SaveReportAsync(new() { MeetingId = meeting.Id, InputFingerprint = fp, ModelName = "test-report", ReportJson = "{\"legacy\":true}" });

        var stt = new TestTranscriber();
        var report = new TestReportProvider();
        await using var pipeline = CreatePipeline(stt, report);

        await pipeline.RecoverPendingJobsAsync();
        await pipeline.ProcessMeetingAsync(meeting.Id);
        await pipeline.ProcessMeetingAsync(meeting.Id, requestReport: true);

        Assert.Equal(0, stt.Calls);
        Assert.Equal(0, report.Calls);
        var after = await _repository.GetTranscriptAsync(meeting.Id);
        Assert.Equal(segId, Assert.Single(after.Segments).Id);
        Assert.Equal("Geçmiş toplantı kaydı korundu.", Assert.Single(after.Segments).Text);
        Assert.Equal("Arşiv Katılımcı", Assert.Single(after.Speakers).DisplayName);
        Assert.Equal("{\"legacy\":true}", (await _repository.GetLatestReportAsync(meeting.Id))!.ReportJson);
        Assert.Equal("soniox_v6", (await _repository.GetMeetingAsync(meeting.Id))!.SttProvider);
    }

    private sealed class PerChannelTranscriber(Func<AudioChannelKind, string, AsyncSttTranscriptResult> handler) : IAsyncSttProvider
    {
        public string ProviderName => "per-channel-local";
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default)
            => Task.FromResult(handler(options.Channel, localAudioPath));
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

    private sealed class TestTranscriber : IAsyncSttProvider
    {
        public string ProviderName => "test-local";
        public int Calls { get; private set; }
        public int Attempts { get; private set; }
        public bool Fail { get; set; }
        public Func<CancellationToken, Task> BeforeTranscribe { get; set; } = _ => Task.CompletedTask;
        public IReadOnlyList<AsyncSttToken> Tokens { get; init; } = new[]
        {
            new AsyncSttToken("Raporu cuma gönderelim.", 100, 10_000, "1", "tr", 1),
            new AsyncSttToken("Hayır, onaylamıyorum.", 10_100, 11_200, "2", "tr", 1)
        };
        public async Task<AsyncSttTranscriptResult> TranscribeAsync(string path, AsyncSttOptions options,
            IProgress<int>? progress = null, CancellationToken ct = default)
        {
            Attempts++;
            await BeforeTranscribe(ct); ct.ThrowIfCancellationRequested(); Calls++;
            if (Fail) throw new InvalidOperationException("local failure");
            return new("local", Tokens);
        }
    }
}
