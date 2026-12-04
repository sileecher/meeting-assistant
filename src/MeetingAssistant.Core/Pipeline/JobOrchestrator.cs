using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Pipeline;

public sealed record JobProgressEvent(string MeetingId, MeetingStatus Status, string Message);

public sealed class JobOrchestrator : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secrets;
    private readonly IMeetingRepository _repository;
    private readonly MediaFoundationEncoderService _encoder;
    private readonly IAsyncSttProvider _asyncStt;
    private readonly TranscriptPostProcessor _postProcessor;
    private readonly IReportProvider _reportProvider;
    private readonly ReportValidator _validator;
    private readonly ILogger<JobOrchestrator> _logger;

    private readonly Channel<(string MeetingId, bool RequestReport)> _queue =
        Channel.CreateUnbounded<(string MeetingId, bool RequestReport)>();
    private readonly ConcurrentDictionary<string, byte> _scheduled = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _workers;
    private int _disposed;

    public event EventHandler<JobProgressEvent>? ProgressChanged;

    public JobOrchestrator(
        AppSettings settings,
        ISecretStore secrets,
        IMeetingRepository repository,
        MediaFoundationEncoderService encoder,
        IAsyncSttProvider asyncStt,
        TranscriptPostProcessor postProcessor,
        IReportProvider reportProvider,
        ReportValidator validator,
        ILogger<JobOrchestrator> logger)
    {
        _settings = settings;
        _secrets = secrets;
        _repository = repository;
        _encoder = encoder;
        _asyncStt = asyncStt;
        _postProcessor = postProcessor;
        _reportProvider = reportProvider;
        _validator = validator;
        _logger = logger;
        _workers = Task.WhenAll(Task.Run(RunWorkerAsync), Task.Run(RunWorkerAsync));
    }

    public bool EnqueueMeeting(string meetingId, bool requestReport = false)
    {
        if (!_scheduled.TryAdd(meetingId, 0))
            return false;
        if (_queue.Writer.TryWrite((meetingId, requestReport)))
            return true;
        _scheduled.TryRemove(meetingId, out _);
        return false;
    }

    public async Task RecoverPendingJobsAsync(CancellationToken ct = default)
    {
        var pending = await _repository.GetRecoverableMeetingsAsync(ct).ConfigureAwait(false);
        foreach (var meeting in pending)
        {
            if (meeting.Status == MeetingStatus.Live)
            {
                if (!await RecoverRecordingAsync(meeting, ct).ConfigureAwait(false))
                    continue;
            }
            EnqueueMeeting(meeting.Id);
        }
    }

    private async Task<bool> RecoverRecordingAsync(MeetingRecord meeting, CancellationToken ct)
    {
        if (meeting.Id.Length == 0 || Path.GetFileName(meeting.Id) != meeting.Id || meeting.Id is "." or "..")
            throw new InvalidDataException("Geçersiz kayıt kimliği.");

        var tracks = CrashSafePcmWriter.RecoverTracks(Path.Combine(_settings.RecordingsDirectory, meeting.Id));
        if (tracks.Count == 0)
        {
            await SetStatusAsync(meeting, MeetingStatus.Failed,
                "Yarıda kalan kayıttan ses verisi kurtarılamadı.", ct,
                error: "Yarıda kalan kayıttan ses verisi kurtarılamadı.").ConfigureAwait(false);
            return false;
        }

        meeting.AudioTracksJson = JsonSerializer.Serialize(tracks);
        meeting.DurationMs = tracks.Max(t => t.TotalSamplesWritten * 1000 / t.SampleRate);
        meeting.Status = MeetingStatus.Recorded;
        await _repository.UpsertMeetingAsync(meeting, ct).ConfigureAwait(false);
        Notify(meeting, $"Kesintiden önce diske yazılan kayıt kurtarıldı ({tracks.Count} kanal).");
        return true;
    }

    private async Task RunWorkerAsync()
    {
        try
        {
            await foreach (var (meetingId, requestReport) in _queue.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                try
                {
                    await RunScheduledAsync(meetingId, requestReport, _shutdown.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!_shutdown.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Meeting worker could not finish {MeetingId}", meetingId);
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    public async Task ProcessMeetingAsync(string meetingId, CancellationToken ct = default, bool requestReport = false)
    {
        if (!_scheduled.TryAdd(meetingId, 0))
            return;
        await RunScheduledAsync(meetingId, requestReport, ct).ConfigureAwait(false);
    }

    private async Task RunScheduledAsync(string meetingId, bool requestReport, CancellationToken ct)
    {
        try
        {
            await ProcessCoreAsync(meetingId, requestReport, ct).ConfigureAwait(false);
        }
        finally
        {
            _scheduled.TryRemove(meetingId, out _);
        }
    }

    private async Task ProcessCoreAsync(string meetingId, bool requestReport, CancellationToken ct)
    {
        var meeting = await _repository.GetMeetingAsync(meetingId, ct).ConfigureAwait(false);
        if (meeting is null || meeting.Status == MeetingStatus.Live)
            return;

        bool transcriptReady = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined;
        var access = _secrets.Load();
        bool canTranscribe = !string.IsNullOrWhiteSpace(access.SonioxApiKey);
        var jobs = new List<ExternalTrackJobRef>();
        try
        {
            jobs = JsonSerializer.Deserialize<List<ExternalTrackJobRef>>(meeting.ExternalJobsJson) ?? new();
            if (!transcriptReady)
            {
                if (!canTranscribe)
                {
                    await SetStatusAsync(meeting, MeetingStatus.Recorded,
                        "Ses yerelde hazır. Transkript için Soniox anahtarını ekleyin.", ct).ConfigureAwait(false);
                    return;
                }

                var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
                tracks = await PrepareTracksAsync(meeting, tracks, ct).ConfigureAwait(false);
                var streams = await TranscribeTracksAsync(meeting, tracks, jobs, ct).ConfigureAwait(false);
                var final = _postProcessor.Process(meeting.Id, streams);
                await _repository.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined,
                    final.Speakers, final.Segments, ct).ConfigureAwait(false);

                transcriptReady = true;
                meeting.TranscriptSource = TranscriptSourceMode.AsyncRefined;
                meeting.Status = final.Segments.All(segment => segment.IsFiller)
                    ? MeetingStatus.NoSpeech : MeetingStatus.TranscriptReady;
                Notify(meeting, meeting.Status == MeetingStatus.NoSpeech
                    ? "Kayıtta raporlanabilir konuşma bulunamadı."
                    : "Konuşmacı bazlı transkript hazır.");
            }

            if (meeting.Status == MeetingStatus.NoSpeech ||
                (!requestReport && !_settings.AutoGenerateReport && meeting.Status != MeetingStatus.Summarizing))
                return;
            if (!string.IsNullOrWhiteSpace(access.OpenAiApiKey))
                await WriteReportAsync(meeting, ct).ConfigureAwait(false);
            else if (meeting.Status != MeetingStatus.Completed)
                await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                    "Transkript hazır. Rapor için OpenAI anahtarını ekleyin.", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Meeting pipeline failed for {MeetingId}", meetingId);
            var status = transcriptReady ? MeetingStatus.TranscriptReady : MeetingStatus.Failed;
            var message = transcriptReady ? $"Transkript hazır. Rapor hatası: {ex.Message}" : $"Transkript hazırlanamadı: {ex.Message}";
            await SetStatusAsync(meeting, status, message, ct, message).ConfigureAwait(false);
        }
        finally
        {
            if (canTranscribe && !ct.IsCancellationRequested)
                await CleanUpRemoteResultsAsync(meeting, jobs, ct).ConfigureAwait(false);
        }
    }

    private async Task<List<RecordedTrackMetadata>> PrepareTracksAsync(
        MeetingRecord meeting, IReadOnlyList<RecordedTrackMetadata> tracks, CancellationToken ct)
    {
        if (tracks.Count == 0)
            throw new InvalidDataException("Bu toplantıya ait ses dosyası bulunamadı.");

        if (meeting.Status != MeetingStatus.Transcribing)
            await SetStatusAsync(meeting, MeetingStatus.Encoding, "Ses kanalları hazırlanıyor.", ct).ConfigureAwait(false);
        var usableTracks = new List<RecordedTrackMetadata>();
        foreach (var track in tracks)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(track.EncodedM4aPath))
            {
                usableTracks.Add(track);
                continue;
            }
            if (!File.Exists(track.PcmPath))
                throw new FileNotFoundException($"{track.Channel} ses dosyası bulunamadı.");
            if (new FileInfo(track.PcmPath).Length < 2)
                continue;

            var output = track.EncodedM4aPath ?? Path.ChangeExtension(track.PcmPath, ".m4a");
            _encoder.EncodePcmToAacM4a(track.PcmPath, output, track.SampleRate);
            usableTracks.Add(track with { EncodedM4aPath = output });
        }

        var remote = usableTracks.FirstOrDefault(t => t.Channel == AudioChannelKind.RemoteLoopback);
        var local = usableTracks.FirstOrDefault(t => t.Channel == AudioChannelKind.LocalMic);
        if (remote is not null && local is not null && File.Exists(remote.PcmPath) && File.Exists(local.PcmPath))
        {
            var mixPath = Path.Combine(Path.GetDirectoryName(remote.PcmPath)!, "playback.m4a");
            if (!File.Exists(mixPath))
                _encoder.MixDualPcmForPlayback(remote.PcmPath, local.PcmPath, mixPath);
            meeting.PlaybackAudioPath = mixPath;
        }
        else
        {
            meeting.PlaybackAudioPath = usableTracks.FirstOrDefault()?.EncodedM4aPath;
        }
        meeting.AudioTracksJson = JsonSerializer.Serialize(usableTracks.Count > 0 ? usableTracks : tracks);
        meeting.Status = MeetingStatus.Transcribing;
        await _repository.UpsertMeetingAsync(meeting, ct).ConfigureAwait(false);
        Notify(meeting, "Ses konuşmacılara ayrılarak çözümleniyor.");
        return usableTracks;
    }

    private async Task<IReadOnlyList<ChannelTokenStream>> TranscribeTracksAsync(
        MeetingRecord meeting, IReadOnlyList<RecordedTrackMetadata> tracks, List<ExternalTrackJobRef> jobs,
        CancellationToken ct)
    {
        var streams = new List<ChannelTokenStream>();
        var pending = new List<(ExternalTrackJobRef Job, bool IsSingleLocal)>();
        var glossary = JsonSerializer.Deserialize<StructuredGlossary>(meeting.GlossaryJson);

        // Submit both channels before waiting on either one. Each response is checkpointed separately.
        foreach (var track in tracks)
        {
            bool isSingleLocal = track.Channel == AudioChannelKind.LocalMic && !meeting.LocalMultiSpeaker;
            var cached = await _repository.GetTrackTranscriptAsync(meeting.Id, track.Channel, ct).ConfigureAwait(false);
            if (cached is not null)
            {
                streams.Add(new ChannelTokenStream(track.Channel, isSingleLocal, cached.Tokens));
                continue;
            }

            var job = jobs.FirstOrDefault(j => j.Channel == track.Channel) ??
                new ExternalTrackJobRef(track.Channel, null, null, false, false);
            if (job.ExternalJobId is null)
            {
                if (job.ExternalFileId is null || job.RemoteFileDeleted)
                {
                    var fileId = await _asyncStt.UploadAudioAsync(track.EncodedM4aPath!, ct).ConfigureAwait(false);
                    job = job with { ExternalFileId = fileId, RemoteFileDeleted = false };
                    await SaveJobRefAsync(meeting, jobs, job, ct).ConfigureAwait(false);
                }
                var options = new AsyncSttOptions { Channel = track.Channel, EnableSpeakerDiarization = !isSingleLocal, Glossary = glossary };
                try
                {
                    var jobId = await _asyncStt.StartTranscriptionJobAsync(job.ExternalFileId!, options, ct).ConfigureAwait(false);
                    job = job with { ExternalJobId = jobId, RemoteJobDeleted = false, Completed = false };
                    await SaveJobRefAsync(meeting, jobs, job, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    await SaveJobRefAsync(meeting, jobs, job with { ExternalFileId = null }, ct).ConfigureAwait(false);
                    throw;
                }
            }
            pending.Add((job, isSingleLocal));
        }

        foreach (var (job, isSingleLocal) in pending)
        {
            var result = await FetchCompletedTrackAsync(meeting, jobs, job, ct).ConfigureAwait(false);
            streams.Add(new ChannelTokenStream(job.Channel, isSingleLocal, result.Tokens));
        }
        return streams;
    }

    private async Task<AsyncSttTranscriptResult> FetchCompletedTrackAsync(
        MeetingRecord meeting, List<ExternalTrackJobRef> jobs, ExternalTrackJobRef job, CancellationToken ct)
    {
        string jobId = job.ExternalJobId!;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            while (true)
            {
                AsyncSttJobState state;
                try
                {
                    state = await _asyncStt.GetJobStatusAsync(jobId, wait.Token).ConfigureAwait(false);
                }
                catch (HttpRequestException ex) when (IsTransient(ex))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), wait.Token).ConfigureAwait(false);
                    continue;
                }
                if (state.Status == AsyncSttJobStatus.Completed)
                    break;
                if (state.Status == AsyncSttJobStatus.Failed)
                {
                    if (await TryCleanupAsync(token => _asyncStt.DeleteRemoteTranscriptionAsync(jobId, token), jobId, ct).ConfigureAwait(false))
                        await SaveJobRefAsync(meeting, jobs, job with { ExternalJobId = null, Completed = false }, ct).ConfigureAwait(false);
                    throw new InvalidOperationException($"Soniox transkripsiyon hatası: {state.ErrorMessage ?? "bilinmeyen hata"}.");
                }
                await Task.Delay(TimeSpan.FromSeconds(2), wait.Token).ConfigureAwait(false);
            }

            var result = await _asyncStt.FetchTranscriptAsync(jobId, wait.Token).ConfigureAwait(false);
            await _repository.SaveTrackTranscriptAsync(meeting.Id, job.Channel, result, ct).ConfigureAwait(false);
            await SaveJobRefAsync(meeting, jobs, job with { Completed = true }, ct).ConfigureAwait(false);
            return result;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            await SaveJobRefAsync(meeting, jobs, job with { ExternalJobId = null, Completed = false }, ct).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Soniox işi bekleme süresini aştı. Mevcut iş kimliğiyle yeniden denenebilir.");
        }
    }

    private async Task CleanUpRemoteResultsAsync(MeetingRecord meeting, List<ExternalTrackJobRef> jobs, CancellationToken ct)
    {
        foreach (var stored in jobs.ToArray())
        {
            if ((stored.RemoteJobDeleted && stored.RemoteFileDeleted) ||
                await _repository.GetTrackTranscriptAsync(meeting.Id, stored.Channel, ct).ConfigureAwait(false) is null)
                continue;
            var job = stored;
            if (job.ExternalJobId is { } jobId && !job.RemoteJobDeleted &&
                await TryCleanupAsync(token => _asyncStt.DeleteRemoteTranscriptionAsync(jobId, token), jobId, ct).ConfigureAwait(false))
            {
                job = job with { RemoteJobDeleted = true };
                await SaveJobRefAsync(meeting, jobs, job, ct).ConfigureAwait(false);
            }
            if (job.ExternalFileId is { } fileId && !job.RemoteFileDeleted &&
                await TryCleanupAsync(token => _asyncStt.DeleteRemoteFileAsync(fileId, token), fileId, ct).ConfigureAwait(false))
            {
                job = job with { RemoteFileDeleted = true };
                await SaveJobRefAsync(meeting, jobs, job, ct).ConfigureAwait(false);
            }
            if ((job.ExternalJobId is not null && !job.RemoteJobDeleted) || (job.ExternalFileId is not null && !job.RemoteFileDeleted))
                Notify(meeting, "Soniox bulut temizliği bekliyor. Yeniden denemek için analizi açın veya uygulamayı yeniden başlatın.");
        }
    }

    private async Task<bool> TryCleanupAsync(Func<CancellationToken, Task> delete, string id, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await delete(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "Cloud cleanup for {Id} remains pending", id);
            return false;
        }
    }

    private async Task WriteReportAsync(MeetingRecord meeting, CancellationToken ct)
    {
        var transcript = await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false);
        var request = ReportGenerationRequest.FromTranscript(meeting, transcript.Speakers, transcript.Segments);
        if (request.ActiveSegments.Count == 0)
        {
            await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                "Rapor için dahil edilen konuşma satırı bulunamadı.", ct).ConfigureAwait(false);
            return;
        }

        var fingerprint = _validator.ComputeInputFingerprint(request);
        var previous = await _repository.GetLatestReportAsync(meeting.Id, ct).ConfigureAwait(false);
        if (previous?.InputFingerprint == fingerprint && previous.ModelName == _reportProvider.ModelName)
        {
            await SetStatusAsync(meeting, MeetingStatus.Completed, "Transkript ve çift dilli rapor güncel.", ct).ConfigureAwait(false);
            return;
        }

        await SetStatusAsync(meeting, MeetingStatus.Summarizing, "Türkçe ve İngilizce rapor taslağı hazırlanıyor.", ct).ConfigureAwait(false);
        var generated = await _reportProvider.GenerateBilingualReportAsync(request, ct).ConfigureAwait(false);
        var validation = _validator.ValidateAndSanitize(generated.Report, request);
        await _repository.SaveReportAsync(new MeetingReportRecord
        {
            MeetingId = meeting.Id,
            Version = (previous?.Version ?? 0) + 1,
            InputFingerprint = fingerprint,
            MeetingType = validation.SanitizedReport.MeetingType,
            ReportJson = JsonSerializer.Serialize(validation.SanitizedReport),
            UnverifiedCount = validation.UnverifiedItemCount,
            ModelName = generated.ModelName
        }, ct).ConfigureAwait(false);
        await SetStatusAsync(meeting, MeetingStatus.Completed, "Transkript ve çift dilli rapor taslağı hazır.", ct).ConfigureAwait(false);
    }

    private async Task SetStatusAsync(MeetingRecord meeting, MeetingStatus status, string message, CancellationToken ct, string? error = null)
    {
        await _repository.UpdateMeetingStatusAsync(meeting.Id, status, error, ct).ConfigureAwait(false);
        meeting.Status = status;
        meeting.ErrorMessage = error;
        Notify(meeting, message);
    }

    private void Notify(MeetingRecord meeting, string message) =>
        ProgressChanged?.Invoke(this, new JobProgressEvent(meeting.Id, meeting.Status, message));

    private async Task SaveJobRefAsync(MeetingRecord meeting, List<ExternalTrackJobRef> jobs, ExternalTrackJobRef job, CancellationToken ct)
    {
        int index = jobs.FindIndex(j => j.Channel == job.Channel);
        if (index < 0)
            jobs.Add(job);
        else
            jobs[index] = job;
        meeting.ExternalJobsJson = JsonSerializer.Serialize(jobs);
        await _repository.UpdateExternalJobsJsonAsync(meeting.Id, meeting.ExternalJobsJson, ct).ConfigureAwait(false);
    }

    private static bool IsTransient(HttpRequestException error) =>
        error.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
        (int?)error.StatusCode >= 500;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _queue.Writer.TryComplete();
        _shutdown.Cancel();
        await _workers.ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
