using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Pipeline;

public sealed record JobProgressEvent(
    string MeetingId,
    MeetingStatus Status,
    string Message,
    string? RunId = null,
    JobOperationKind OperationKind = JobOperationKind.LocalTranscribe,
    JobProgressStage Stage = JobProgressStage.Queued,
    int? ProgressPercent = null);

public sealed record JobSettingsSnapshot(
    string LocalModelId,
    string PreferredLanguage,
    bool EnableAutomaticDiarization,
    float DiarizationClusterThreshold,
    int DiarizationExpectedSpeakers,
    int LocalThreads,
    string SonioxAsyncModel);

public sealed record JobRequest(
    string MeetingId,
    JobOperationKind OperationKind,
    string RunId,
    bool RequestReport = false,
    bool ForceReextract = false,
    string TriggerAction = "user_action",
    JobSettingsSnapshot? SettingsSnapshot = null,
    SonioxAsyncRunOptions? SonioxOptions = null,
    string? ResumeRemoteJobId = null,
    IReadOnlyDictionary<string, string>? PersonalMaskingMap = null,
    string? ExpectedPreparedViewHash = null);

public sealed class JobOrchestrator : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secrets;
    private readonly IMeetingRepository _repository;
    private readonly MediaFoundationEncoderService _encoder;
    private readonly IAsyncSttProvider _asyncStt;
    private readonly ISpeakerDiarizer? _diarizer;
    private readonly SonioxAsyncCoordinator? _sonioxCoordinator;
    private readonly LocalVoiceProfileService? _voiceProfileService;
    private readonly TranscriptPostProcessor _postProcessor;
    private readonly IReportProvider _reportProvider;
    private readonly ReportValidator _validator;
    private readonly ILogger<JobOrchestrator> _logger;

    private readonly Channel<JobRequest> _queue = Channel.CreateUnbounded<JobRequest>();
    private readonly ConcurrentDictionary<string, byte> _scheduled = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, JobProgressEvent> _latestProgress = new(StringComparer.Ordinal);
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
        ILogger<JobOrchestrator> logger,
        ISpeakerDiarizer? diarizer = null,
        SonioxAsyncCoordinator? sonioxCoordinator = null,
        LocalVoiceProfileService? voiceProfileService = null)
    {
        _settings = settings;
        _secrets = secrets;
        _repository = repository;
        _encoder = encoder;
        _asyncStt = asyncStt;
        _diarizer = diarizer;
        _sonioxCoordinator = sonioxCoordinator;
        _voiceProfileService = voiceProfileService;
        _postProcessor = postProcessor;
        _reportProvider = reportProvider;
        _validator = validator;
        _logger = logger;
        _workers = Task.WhenAll(Task.Run(RunWorkerAsync), Task.Run(RunWorkerAsync));
    }

    public JobProgressEvent? GetLatestProgress(string meetingId) =>
        _latestProgress.TryGetValue(meetingId, out var ev) ? ev : null;

    public bool IsMeetingActive(string meetingId) =>
        _active.ContainsKey(meetingId) || _scheduled.ContainsKey(meetingId);

    private JobSettingsSnapshot CaptureSettingsSnapshot(string? languageOverride = null) => new(
        LocalModelId: _settings.LocalModelId,
        PreferredLanguage: string.IsNullOrWhiteSpace(languageOverride) ? _settings.PreferredLanguage : languageOverride,
        EnableAutomaticDiarization: _settings.EnableAutomaticDiarization,
        DiarizationClusterThreshold: _settings.DiarizationClusterThreshold,
        DiarizationExpectedSpeakers: _settings.DiarizationExpectedSpeakers,
        LocalThreads: _settings.LocalThreads,
        SonioxAsyncModel: _settings.SonioxAsyncModel);

    public bool EnqueueMeeting(string meetingId, bool requestReport = false)
    {
        var req = new JobRequest(
            MeetingId: meetingId,
            OperationKind: requestReport ? JobOperationKind.GenerateReport : JobOperationKind.LocalTranscribe,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: requestReport,
            ForceReextract: false,
            TriggerAction: requestReport ? "user_generate_report" : "user_local_transcribe",
            SettingsSnapshot: CaptureSettingsSnapshot());
        return EnqueueOperation(req);
    }

    public bool EnqueueOperation(JobRequest request)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_scheduled.TryAdd(request.MeetingId, 0))
            return false;
        var enriched = request.SettingsSnapshot is null
            ? request with { SettingsSnapshot = CaptureSettingsSnapshot() }
            : request;
        if (_queue.Writer.TryWrite(enriched))
        {
            Notify(enriched.MeetingId, MeetingStatus.Recorded, AppText.Get("Job.StageQueued"),
                enriched.RunId, enriched.OperationKind, JobProgressStage.Queued, null);
            return true;
        }
        _scheduled.TryRemove(request.MeetingId, out _);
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
            else if (meeting.Status is MeetingStatus.Encoding or MeetingStatus.Transcribing or MeetingStatus.Summarizing)
            {
                var status = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined
                    ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded;
                await SetStatusAsync(meeting, status, AppText.Get("Recording.Recovered"), ct,
                    AppText.Get("Recording.Recovered"), stage: JobProgressStage.ReadyForReview).ConfigureAwait(false);
            }
            // Startup is local offline recovery only. Never start provider or remote cleanup calls here.
        }
    }

    private async Task<bool> RecoverRecordingAsync(MeetingRecord meeting, CancellationToken ct)
    {
        if (meeting.Id.Length == 0 || Path.GetFileName(meeting.Id) != meeting.Id || meeting.Id is "." or "..")
            throw new InvalidDataException(AppText.Get("Message032"));

        var tracks = CrashSafePcmWriter.RecoverTracks(Path.Combine(_settings.RecordingsDirectory, meeting.Id));
        if (tracks.Count == 0)
        {
            await SetStatusAsync(meeting, MeetingStatus.Failed,
                AppText.Get("Message033"), ct,
                error: AppText.Get("Message034"), stage: JobProgressStage.Failed).ConfigureAwait(false);
            return false;
        }

        meeting.AudioTracksJson = JsonSerializer.Serialize(tracks);
        meeting.DurationMs = tracks.Max(t => t.TotalSamplesWritten * 1000 / t.SampleRate);
        meeting.Status = MeetingStatus.Recorded;
        meeting.ErrorMessage = AppText.Get("Recording.Recovered");
        await _repository.UpsertMeetingAsync(meeting, ct).ConfigureAwait(false);
        Notify(meeting.Id, meeting.Status, AppText.Format("Message035", tracks.Count),
            stage: JobProgressStage.ReadyForReview);
        return true;
    }

    private async Task RunWorkerAsync()
    {
        try
        {
            await foreach (var request in _queue.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                try
                {
                    await RunScheduledAsync(request, _shutdown.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!_shutdown.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Meeting worker could not finish {MeetingId}", request.MeetingId);
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    public async Task ProcessMeetingAsync(string meetingId, CancellationToken ct = default, bool requestReport = false)
    {
        var req = new JobRequest(
            MeetingId: meetingId,
            OperationKind: requestReport ? JobOperationKind.GenerateReport : JobOperationKind.LocalTranscribe,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: requestReport,
            ForceReextract: false,
            TriggerAction: requestReport ? "user_generate_report" : "user_local_transcribe",
            SettingsSnapshot: CaptureSettingsSnapshot());
        await ProcessOperationAsync(req, ct).ConfigureAwait(false);
    }

    public async Task ProcessOperationAsync(JobRequest request, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_scheduled.TryAdd(request.MeetingId, 0))
            return;
        var enriched = request.SettingsSnapshot is null
            ? request with { SettingsSnapshot = CaptureSettingsSnapshot() }
            : request;
        await RunScheduledAsync(enriched, ct).ConfigureAwait(false);
    }

    private async Task RunScheduledAsync(JobRequest request, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        _active[request.MeetingId] = cancel;
        try
        {
            await ProcessCoreAsync(request, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            _active.TryRemove(request.MeetingId, out _);
            _scheduled.TryRemove(request.MeetingId, out _);
        }
    }

    public bool CancelMeeting(string meetingId)
    {
        if (!_active.TryGetValue(meetingId, out var cancel)) return false;
        try { cancel.Cancel(); return true; } catch (ObjectDisposedException) { return false; }
    }

    private async Task ProcessCoreAsync(JobRequest request, CancellationToken ct)
    {
        var meeting = await _repository.GetMeetingAsync(request.MeetingId, ct).ConfigureAwait(false);
        if (meeting is null || meeting.Status == MeetingStatus.Live)
            return;

        var snapshot = request.SettingsSnapshot ?? CaptureSettingsSnapshot(meeting.PreferredLanguage);
        bool transcriptReady = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined;
        var access = _secrets.Load();

        try
        {
            switch (request.OperationKind)
            {
                case JobOperationKind.RediarizeOnly:
                    await RunRediarizeOnlyAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                    return;

                case JobOperationKind.RegroupSonioxTokens:
                    await RunRegroupSonioxTokensAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                    return;

                case JobOperationKind.SonioxAsyncTranscribe:
                    await RunSonioxAsyncTranscribeAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                    return;

                case JobOperationKind.ResumeJob:
                    await RunResumeRemoteJobAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                    return;

                case JobOperationKind.GenerateReport:
                    // Backward-compatible: if transcript is not ready yet (e.g. legacy pipeline tests with requestReport=true),
                    // run local transcription first, then generate report.
                    if (!transcriptReady)
                    {
                        await RunLocalTranscribeAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                        transcriptReady = true;
                        meeting = (await _repository.GetMeetingAsync(meeting.Id, ct).ConfigureAwait(false)) ?? meeting;
                    }
                    if (meeting.Status == MeetingStatus.NoSpeech)
                        return;
                    if (!string.IsNullOrWhiteSpace(access.OpenAiApiKey))
                        await WriteReportAsync(meeting, request, ct).ConfigureAwait(false);
                    else if (meeting.Status != MeetingStatus.Completed)
                        await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                            AppText.Get("Message039"), ct, runId: request.RunId, op: request.OperationKind,
                            stage: JobProgressStage.ReadyForReview).ConfigureAwait(false);
                    return;

                case JobOperationKind.LocalTranscribe:
                default:
                    if (!transcriptReady || request.ForceReextract)
                    {
                        await RunLocalTranscribeAsync(meeting, request, snapshot, ct).ConfigureAwait(false);
                        transcriptReady = true;
                    }
                    if (request.RequestReport && meeting.Status != MeetingStatus.NoSpeech)
                    {
                        if (!string.IsNullOrWhiteSpace(access.OpenAiApiKey))
                            await WriteReportAsync(meeting, request, ct).ConfigureAwait(false);
                        else if (meeting.Status != MeetingStatus.Completed)
                            await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                                AppText.Get("Message039"), ct, runId: request.RunId, op: request.OperationKind,
                                stage: JobProgressStage.ReadyForReview).ConfigureAwait(false);
                    }
                    return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _repository.UpdateTranscriptRunStatusAsync(request.RunId, "Cancelled", false, CancellationToken.None).ConfigureAwait(false);
            var status = transcriptReady ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded;
            await SetStatusAsync(meeting, status, AppText.Get("Transcription.Cancelled"), CancellationToken.None,
                AppText.Get("Transcription.Cancelled"), request.RunId, request.OperationKind, JobProgressStage.Cancelled).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Meeting pipeline failed for {MeetingId}", request.MeetingId);
            await _repository.UpdateTranscriptRunStatusAsync(request.RunId, "Failed", false, CancellationToken.None).ConfigureAwait(false);
            var status = transcriptReady ? MeetingStatus.TranscriptReady : MeetingStatus.Failed;
            var message = transcriptReady ? AppText.Format("Message040", ex.Message) : AppText.Format("Message041", ex.Message);
            await SetStatusAsync(meeting, status, message, ct, message, request.RunId, request.OperationKind, JobProgressStage.Failed).ConfigureAwait(false);
        }
    }

    private async Task RunLocalTranscribeAsync(
        MeetingRecord meeting, JobRequest request, JobSettingsSnapshot snapshot, CancellationToken ct)
    {
        var previousTranscript = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined
            ? await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false)
            : null;
        var previousRunId = meeting.ActiveTranscriptRunId;

        var effectiveOptionsJson = JsonSerializer.Serialize(new
        {
            language = meeting.PreferredLanguage,
            model = snapshot.LocalModelId,
            diarization = snapshot.EnableAutomaticDiarization,
            threshold = snapshot.DiarizationClusterThreshold,
            expectedSpeakers = snapshot.DiarizationExpectedSpeakers
        });

        var run = new TranscriptRunRecord
        {
            RunId = request.RunId,
            MeetingId = meeting.Id,
            VersionNumber = 0,
            Provider = _asyncStt.ProviderName,
            ModelVersion = snapshot.LocalModelId,
            SourceChannel = "All",
            OperationKind = JobOperationKind.LocalTranscribe,
            TriggerAction = request.TriggerAction,
            BasedOnRunId = previousRunId,
            EffectiveOptionsJson = effectiveOptionsJson,
            Status = "Working",
            IsActive = false
        };
        await _repository.CreateTranscriptRunAsync(run, ct).ConfigureAwait(false);

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        tracks = await PrepareTracksAsync(meeting, tracks, request, ct).ConfigureAwait(false);
        var (streams, diarizationWarning) = await TranscribeTracksAsync(meeting, tracks, request, snapshot, ct).ConfigureAwait(false);
        var final = _postProcessor.Process(meeting.Id, streams, runId: request.RunId);

        var speakers = final.Speakers.ToList();
        var segments = final.Segments.ToList();
        if (previousTranscript is not null && previousTranscript.Segments.Count > 0)
        {
            TranscriptVersionService.ApplySelectiveCarryover(
                previousRunId ?? "legacy", request.RunId,
                previousTranscript.Speakers, previousTranscript.Segments,
                speakers, segments);
        }

        await ApplyOptionalVoiceProfileSuggestionsAsync(tracks, speakers, segments, ct).ConfigureAwait(false);

        await _repository.PromoteTranscriptRunAsync(
            meeting.Id, request.RunId, speakers, segments, ct, sttProvider: _asyncStt.ProviderName).ConfigureAwait(false);
        meeting.SttProvider = _asyncStt.ProviderName;
        meeting.ActiveTranscriptRunId = request.RunId;
        meeting.TranscriptSource = TranscriptSourceMode.AsyncRefined;

        meeting.Status = segments.All(segment => segment.IsFiller)
            ? MeetingStatus.NoSpeech : MeetingStatus.TranscriptReady;
        if (!string.IsNullOrWhiteSpace(diarizationWarning) && meeting.Status == MeetingStatus.TranscriptReady)
        {
            meeting.ErrorMessage = diarizationWarning;
            await _repository.UpdateMeetingStatusAsync(meeting.Id, meeting.Status, diarizationWarning, ct).ConfigureAwait(false);
        }

        Notify(meeting.Id, meeting.Status,
            meeting.Status == MeetingStatus.NoSpeech ? AppText.Get("Message037") : AppText.Get("Message038"),
            request.RunId, request.OperationKind, JobProgressStage.ReadyForReview, 100);
    }

    private async Task RunRediarizeOnlyAsync(
        MeetingRecord meeting, JobRequest request, JobSettingsSnapshot snapshot, CancellationToken ct)
    {
        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        if (tracks.Count == 0)
            throw new InvalidDataException(AppText.Get("Message042"));

        if (_diarizer is null)
            throw new InvalidOperationException(AppText.Get("Local.DiarizerUnavailable"));

        var previousTranscript = await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false);
        var previousRunId = meeting.ActiveTranscriptRunId;

        var run = new TranscriptRunRecord
        {
            RunId = request.RunId,
            MeetingId = meeting.Id,
            VersionNumber = 0,
            Provider = "whisper_local_rediarize",
            ModelVersion = snapshot.LocalModelId,
            SourceChannel = "All",
            OperationKind = JobOperationKind.RediarizeOnly,
            TriggerAction = request.TriggerAction,
            BasedOnRunId = previousRunId,
            EffectiveOptionsJson = JsonSerializer.Serialize(new
            {
                threshold = snapshot.DiarizationClusterThreshold,
                expectedSpeakers = snapshot.DiarizationExpectedSpeakers
            }),
            Status = "Working",
            IsActive = false
        };
        await _repository.CreateTranscriptRunAsync(run, ct).ConfigureAwait(false);

        Notify(meeting.Id, MeetingStatus.Transcribing, AppText.Get("Local.Rediarizing"),
            request.RunId, request.OperationKind, JobProgressStage.Diarizing, null);

        var streams = new List<ChannelTokenStream>();
        string? diarizationWarning = null;
        foreach (var track in tracks)
        {
            ct.ThrowIfCancellationRequested();
            // Strictly reuse stored raw local STT tokens: ZERO Whisper/STT calls and ZERO paid API calls.
            var rawCache = await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, track.Channel, _asyncStt.ProviderName, ct).ConfigureAwait(false);
            AsyncSttTranscriptResult? rawTranscript = rawCache is not null
                ? JsonSerializer.Deserialize<AsyncSttTranscriptResult>(rawCache.ResultJson)
                : await _repository.GetTrackTranscriptAsync(meeting.Id, track.Channel, ct).ConfigureAwait(false);

            if (rawTranscript is null)
                throw new InvalidOperationException(AppText.Get("Local.RediarizeMissingRaw"));

            var audioPath = File.Exists(track.PcmPath) ? track.PcmPath : track.EncodedM4aPath;
            if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
                throw new FileNotFoundException(AppText.Format("Message044", AppText.Channel(track.Channel)));

            var rawTokens = rawTranscript.Tokens
                .Select(t => t with { Speaker = null, ReviewHints = null })
                .ToList();

            var diarization = await _diarizer.DiarizeAsync(
                audioPath,
                new DiarizationOptions(
                    ExpectedSpeakerCount: snapshot.DiarizationExpectedSpeakers >= 2 ? snapshot.DiarizationExpectedSpeakers : null,
                    ClusterThreshold: snapshot.DiarizationClusterThreshold,
                    MaxThreads: snapshot.LocalThreads),
                new Progress<string>(msg => Notify(meeting.Id, MeetingStatus.Transcribing, msg,
                    request.RunId, request.OperationKind, JobProgressStage.Diarizing, null)),
                ct).ConfigureAwait(false);

            IReadOnlyList<AsyncSttToken> alignedTokens = rawTokens;
            if (diarization.Succeeded && diarization.Segments.Count > 0)
            {
                var aligned = SpeakerDiarizationAligner.Align(rawTokens, diarization.Segments, track.Channel);
                alignedTokens = aligned.Tokens;
                if (rawCache is not null)
                {
                    var dKey = TranscriptVersionService.ComputeDiarizationCacheKey(
                        rawCache.CacheKey, "sherpa_onnx_v1", snapshot.DiarizationClusterThreshold,
                        snapshot.DiarizationExpectedSpeakers >= 2 ? snapshot.DiarizationExpectedSpeakers : null);
                    await _repository.SaveDiarizationCacheAsync(new DiarizationCacheEntry
                    {
                        CacheKey = dKey,
                        MeetingId = meeting.Id,
                        Channel = track.Channel,
                        RawTranscriptCacheKey = rawCache.CacheKey,
                        DiarizationModel = "sherpa_onnx_v1",
                        ClusterThreshold = snapshot.DiarizationClusterThreshold,
                        ExpectedSpeakerCount = snapshot.DiarizationExpectedSpeakers >= 2 ? snapshot.DiarizationExpectedSpeakers : null,
                        SegmentsJson = JsonSerializer.Serialize(diarization.Segments)
                    }, ct).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(diarization.FallbackReason))
            {
                diarizationWarning = diarization.FallbackReason;
            }

            streams.Add(new ChannelTokenStream(track.Channel, IsSingleLocalUser: false, alignedTokens));
        }

        var final = _postProcessor.Process(meeting.Id, streams, runId: request.RunId);
        var speakers = final.Speakers.ToList();
        var segments = final.Segments.ToList();
        if (previousTranscript.Segments.Count > 0)
        {
            TranscriptVersionService.ApplySelectiveCarryover(
                previousRunId ?? "legacy", request.RunId,
                previousTranscript.Speakers, previousTranscript.Segments,
                speakers, segments);
        }

        await ApplyOptionalVoiceProfileSuggestionsAsync(tracks, speakers, segments, ct).ConfigureAwait(false);

        await _repository.PromoteTranscriptRunAsync(
            meeting.Id, request.RunId, speakers, segments, ct, sttProvider: _asyncStt.ProviderName).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(diarizationWarning))
            await _repository.UpdateMeetingStatusAsync(meeting.Id, MeetingStatus.TranscriptReady, diarizationWarning, ct).ConfigureAwait(false);

        Notify(meeting.Id, MeetingStatus.TranscriptReady, AppText.Get("Message038"),
            request.RunId, request.OperationKind, JobProgressStage.ReadyForReview, 100);
    }

    private async Task RunRegroupSonioxTokensAsync(
        MeetingRecord meeting, JobRequest request, JobSettingsSnapshot snapshot, CancellationToken ct)
    {
        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        var previousTranscript = await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false);
        var previousRunId = meeting.ActiveTranscriptRunId;

        var streams = new List<ChannelTokenStream>();
        foreach (var channel in tracks.Select(t => t.Channel).DefaultIfEmpty(AudioChannelKind.Single).Distinct())
        {
            var cached = await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, channel, "soniox_async", ct).ConfigureAwait(false);
            if (cached is null) continue;
            var parsed = JsonSerializer.Deserialize<AsyncSttTranscriptResult>(cached.ResultJson);
            if (parsed is not null)
                streams.Add(new ChannelTokenStream(channel, IsSingleLocalUser: false, parsed.Tokens));
        }

        if (streams.Count == 0)
            throw new InvalidOperationException(AppText.Get("Soniox.RegroupMissingTokens"));

        var run = new TranscriptRunRecord
        {
            RunId = request.RunId,
            MeetingId = meeting.Id,
            VersionNumber = 0,
            Provider = "soniox_async_regroup",
            ModelVersion = snapshot.SonioxAsyncModel,
            SourceChannel = "All",
            OperationKind = JobOperationKind.RegroupSonioxTokens,
            TriggerAction = request.TriggerAction,
            BasedOnRunId = previousRunId,
            Status = "Working",
            IsActive = false
        };
        await _repository.CreateTranscriptRunAsync(run, ct).ConfigureAwait(false);

        // Soniox tokens go directly to common TranscriptPostProcessor — NEVER through Sherpa SpeakerDiarizationAligner!
        var final = _postProcessor.Process(meeting.Id, streams, runId: request.RunId);
        var speakers = final.Speakers.ToList();
        var segments = final.Segments.ToList();
        if (previousTranscript.Segments.Count > 0)
        {
            TranscriptVersionService.ApplySelectiveCarryover(
                previousRunId ?? "legacy", request.RunId,
                previousTranscript.Speakers, previousTranscript.Segments,
                speakers, segments);
        }

        await ApplyOptionalVoiceProfileSuggestionsAsync(tracks, speakers, segments, ct).ConfigureAwait(false);

        await _repository.PromoteTranscriptRunAsync(
            meeting.Id, request.RunId, speakers, segments, ct, sttProvider: "soniox_async").ConfigureAwait(false);
        Notify(meeting.Id, MeetingStatus.TranscriptReady, AppText.Get("Message038"),
            request.RunId, request.OperationKind, JobProgressStage.ReadyForReview, 100);
    }

    private async Task RunSonioxAsyncTranscribeAsync(
        MeetingRecord meeting, JobRequest request, JobSettingsSnapshot snapshot, CancellationToken ct)
    {
        if (_sonioxCoordinator is null)
            throw new InvalidOperationException(AppText.Get("Soniox.NotConfigured"));
        if (request.SonioxOptions is null)
            throw new InvalidOperationException(AppText.Get("Soniox.ConsentRequired"));

        var previousTranscript = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined
            ? await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false)
            : null;
        var previousRunId = meeting.ActiveTranscriptRunId;

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        tracks = await PrepareTracksAsync(meeting, tracks, request, ct).ConfigureAwait(false);

        var inputs = BuildSonioxAudioInputs(tracks, meeting.DurationMs);
        var run = new TranscriptRunRecord
        {
            RunId = request.RunId,
            MeetingId = meeting.Id,
            VersionNumber = 0,
            Provider = "soniox_async",
            ModelVersion = request.SonioxOptions.Consent.Model,
            SourceChannel = string.Join(",", inputs.Select(i => i.Channel)),
            OperationKind = JobOperationKind.SonioxAsyncTranscribe,
            TriggerAction = request.TriggerAction,
            BasedOnRunId = previousRunId,
            EffectiveOptionsJson = JsonSerializer.Serialize(new
            {
                model = request.SonioxOptions.Consent.Model,
                languageHints = request.SonioxOptions.Consent.LanguageHints,
                termsCount = request.SonioxOptions.Consent.ContextTerms.Count
            }),
            Status = "Working",
            IsActive = false
        };
        await _repository.CreateTranscriptRunAsync(run, ct).ConfigureAwait(false);

        var sonioxResult = await _sonioxCoordinator.ExecuteAsync(
            meeting,
            inputs,
            request.SonioxOptions with { RunId = request.RunId },
            (stage, msg) => Notify(meeting.Id, MeetingStatus.Transcribing, msg,
                request.RunId, request.OperationKind, stage, null),
            ct).ConfigureAwait(false);

        if (!sonioxResult.Succeeded)
        {
            await _repository.UpdateTranscriptRunStatusAsync(request.RunId,
                sonioxResult.ErrorKind == SonioxAsyncErrorKind.CancelledLocally ? "Cancelled" : "Failed",
                false, CancellationToken.None).ConfigureAwait(false);
            var fallbackStatus = previousTranscript is not null && previousTranscript.Segments.Count > 0
                ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded;
            await SetStatusAsync(meeting, fallbackStatus, sonioxResult.ErrorMessage ?? AppText.Get("Soniox.RemoteJobFailed"),
                CancellationToken.None, sonioxResult.ErrorMessage, request.RunId, request.OperationKind,
                sonioxResult.ErrorKind == SonioxAsyncErrorKind.CancelledLocally ? JobProgressStage.Cancelled : JobProgressStage.Failed).ConfigureAwait(false);
            return;
        }

        // CRITICAL: Soniox tokens NEVER pass through Sherpa SpeakerDiarizationAligner;
        // they go straight to the common TranscriptPostProcessor.
        var final = _postProcessor.Process(meeting.Id, sonioxResult.Streams, runId: request.RunId);
        var speakers = final.Speakers.ToList();
        var segments = final.Segments.ToList();
        if (previousTranscript is not null && previousTranscript.Segments.Count > 0)
        {
            TranscriptVersionService.ApplySelectiveCarryover(
                previousRunId ?? "legacy", request.RunId,
                previousTranscript.Speakers, previousTranscript.Segments,
                speakers, segments);
        }

        await ApplyOptionalVoiceProfileSuggestionsAsync(tracks, speakers, segments, ct).ConfigureAwait(false);

        // Archive previous active run, update stt_provider, and activate new run in ONE atomic SQLite transaction!
        await _repository.PromoteTranscriptRunAsync(
            meeting.Id, request.RunId, speakers, segments, ct, sttProvider: "soniox_async").ConfigureAwait(false);
        meeting.SttProvider = "soniox_async";
        meeting.ActiveTranscriptRunId = request.RunId;
        meeting.TranscriptSource = TranscriptSourceMode.AsyncRefined;

        meeting.Status = segments.All(s => s.IsFiller) ? MeetingStatus.NoSpeech : MeetingStatus.TranscriptReady;
        Notify(meeting.Id, meeting.Status,
            meeting.Status == MeetingStatus.NoSpeech ? AppText.Get("Message037") : AppText.Get("Message038"),
            request.RunId, request.OperationKind, JobProgressStage.ReadyForReview, 100);
    }

    private async Task RunResumeRemoteJobAsync(
        MeetingRecord meeting, JobRequest request, JobSettingsSnapshot snapshot, CancellationToken ct)
    {
        if (_sonioxCoordinator is null || string.IsNullOrWhiteSpace(request.ResumeRemoteJobId) || request.SonioxOptions is null)
            throw new InvalidOperationException(AppText.Get("Soniox.NotConfigured"));

        var remoteJob = await _repository.GetRemoteJobAsync(request.ResumeRemoteJobId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Remote job not found.");

        if (!string.Equals(remoteJob.MeetingId, meeting.Id, StringComparison.Ordinal))
            throw new InvalidOperationException(AppText.Get("Soniox.ConsentChanged"));

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        var inputs = BuildSonioxAudioInputs(tracks, meeting.DurationMs);
        var targetInput = inputs.FirstOrDefault(i => i.Channel == remoteJob.Channel)
            ?? throw new FileNotFoundException(AppText.Format("Message044", AppText.Channel(remoteJob.Channel)));

        var previousTranscript = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined
            ? await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false)
            : null;
        var previousRunId = meeting.ActiveTranscriptRunId;

        var res = await _sonioxCoordinator.ResumePendingJobAsync(
            remoteJob.Id,
            meeting,
            targetInput,
            request.SonioxOptions,
            (stage, msg) => Notify(meeting.Id, MeetingStatus.Transcribing, msg,
                remoteJob.RunId, request.OperationKind, stage, null),
            ct).ConfigureAwait(false);

        if (!res.Succeeded)
        {
            await SetStatusAsync(meeting, meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded,
                res.ErrorMessage ?? AppText.Get("Soniox.RemoteJobFailed"), CancellationToken.None, res.ErrorMessage,
                remoteJob.RunId, request.OperationKind, JobProgressStage.Failed).ConfigureAwait(false);
            return;
        }

        // Assemble ALL constituent channels of the meeting before promoting a transcript version.
        var streamsByChannel = res.Streams.ToDictionary(s => s.Channel);
        var allMeetingJobs = await _repository.GetRemoteJobsForMeetingAsync(meeting.Id, ct).ConfigureAwait(false);
        foreach (var chInput in inputs)
        {
            if (streamsByChannel.ContainsKey(chInput.Channel))
                continue;

            var siblingJob = allMeetingJobs.FirstOrDefault(j =>
                j.Id != remoteJob.Id &&
                j.Channel == chInput.Channel &&
                j.ConsentFingerprint == remoteJob.ConsentFingerprint &&
                j.State != RemoteJobState.TranscriptSaved);

            if (siblingJob is not null)
            {
                var sibRes = await _sonioxCoordinator.ResumePendingJobAsync(
                    siblingJob.Id, meeting, chInput, request.SonioxOptions,
                    (stage, msg) => Notify(meeting.Id, MeetingStatus.Transcribing, msg,
                        remoteJob.RunId, request.OperationKind, stage, null), ct).ConfigureAwait(false);
                if (!sibRes.Succeeded || sibRes.Streams.Count == 0)
                {
                    await SetStatusAsync(meeting, meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded,
                        sibRes.ErrorMessage ?? AppText.Get("Soniox.RemoteJobFailed"), CancellationToken.None, sibRes.ErrorMessage,
                        remoteJob.RunId, request.OperationKind, JobProgressStage.Failed).ConfigureAwait(false);
                    return;
                }
                streamsByChannel[chInput.Channel] = sibRes.Streams[0];
                continue;
            }

            var cached = await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, chInput.Channel, "soniox_async", ct).ConfigureAwait(false);
            if (cached is null)
            {
                await SetStatusAsync(meeting, meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded,
                    AppText.Format("Message044", AppText.Channel(chInput.Channel)), CancellationToken.None,
                    AppText.Format("Message044", AppText.Channel(chInput.Channel)),
                    remoteJob.RunId, request.OperationKind, JobProgressStage.Failed).ConfigureAwait(false);
                return;
            }
            var parsed = JsonSerializer.Deserialize<AsyncSttTranscriptResult>(cached.ResultJson);
            if (parsed is null)
                throw new InvalidDataException("Cached Soniox channel transcript could not be read.");
            streamsByChannel[chInput.Channel] = new ChannelTokenStream(chInput.Channel, IsSingleLocalUser: false, parsed.Tokens);
        }

        var orderedStreams = inputs.Select(i => streamsByChannel[i.Channel]).ToList();
        var final = _postProcessor.Process(meeting.Id, orderedStreams, runId: remoteJob.RunId);
        var speakers = final.Speakers.ToList();
        var segments = final.Segments.ToList();
        if (previousTranscript is not null && previousTranscript.Segments.Count > 0)
        {
            TranscriptVersionService.ApplySelectiveCarryover(
                previousRunId ?? "legacy", remoteJob.RunId,
                previousTranscript.Speakers, previousTranscript.Segments,
                speakers, segments);
        }

        await ApplyOptionalVoiceProfileSuggestionsAsync(tracks, speakers, segments, ct).ConfigureAwait(false);
        await _repository.PromoteTranscriptRunAsync(
            meeting.Id, remoteJob.RunId, speakers, segments, ct, sttProvider: "soniox_async").ConfigureAwait(false);
        Notify(meeting.Id, MeetingStatus.TranscriptReady, AppText.Get("Message038"),
            remoteJob.RunId, request.OperationKind, JobProgressStage.ReadyForReview, 100);
    }

    public static IReadOnlyList<SonioxAudioTrackInput> BuildSonioxAudioInputs(
        IReadOnlyList<RecordedTrackMetadata> tracks, long meetingDurationMs) =>
        SonioxConsentBuilder.BuildAudioInputs(tracks, meetingDurationMs);

    private async Task<List<RecordedTrackMetadata>> PrepareTracksAsync(
        MeetingRecord meeting, IReadOnlyList<RecordedTrackMetadata> tracks, JobRequest request, CancellationToken ct)
    {
        if (tracks.Count == 0)
            throw new InvalidDataException(AppText.Get("Message042"));

        if (meeting.Status != MeetingStatus.Transcribing)
            await SetStatusAsync(meeting, MeetingStatus.Encoding, AppText.Get("Message043"), ct,
                runId: request.RunId, op: request.OperationKind, stage: JobProgressStage.Preparing).ConfigureAwait(false);
        var usableTracks = new List<RecordedTrackMetadata>();
        foreach (var track in tracks)
        {
            ct.ThrowIfCancellationRequested();
            AudioIntegrity.ValidateAssociation(_settings.RecordingsDirectory, meeting.Id, track);
            if (File.Exists(track.EncodedM4aPath))
            {
                _encoder.ValidateMedia(track.EncodedM4aPath!);
                usableTracks.Add(track);
                continue;
            }
            if (!File.Exists(track.PcmPath))
                throw new FileNotFoundException(AppText.Format("Message044", AppText.Channel(track.Channel)));
            AudioIntegrity.ValidatePcm(track);

            var output = track.EncodedM4aPath ?? Path.ChangeExtension(track.PcmPath, ".m4a");
            _encoder.EncodePcmToAacM4a(track.PcmPath, output, track.SampleRate);
            _encoder.ValidateMedia(output);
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
        Notify(meeting.Id, meeting.Status, AppText.Get("Message045"),
            request.RunId, request.OperationKind, JobProgressStage.Transcribing, null);
        return usableTracks;
    }

    private async Task<(IReadOnlyList<ChannelTokenStream> Streams, string? DiarizationWarning)> TranscribeTracksAsync(
        MeetingRecord meeting,
        IReadOnlyList<RecordedTrackMetadata> tracks,
        JobRequest request,
        JobSettingsSnapshot snapshot,
        CancellationToken ct)
    {
        var streams = new List<ChannelTokenStream>();
        string? diarizationWarning = null;
        var glossary = JsonSerializer.Deserialize<StructuredGlossary>(meeting.GlossaryJson);
        var effectiveLanguage = string.IsNullOrWhiteSpace(meeting.PreferredLanguage) ? snapshot.PreferredLanguage : meeting.PreferredLanguage;

        foreach (var track in tracks)
        {
            var audioPath = File.Exists(track.PcmPath) ? track.PcmPath : track.EncodedM4aPath!;
            var audioHash = TranscriptVersionService.ComputeAudioSha256(audioPath);
            var effectiveOptsJson = JsonSerializer.Serialize(new
            {
                glossaryTerms = glossary?.Terms ?? new List<string>()
            });
            var rawCacheKey = TranscriptVersionService.ComputeRawSttCacheKey(
                audioHash, track.Channel, TranscriptVersionService.CurrentPrepVersion,
                _asyncStt.ProviderName, snapshot.LocalModelId, effectiveLanguage, effectiveOptsJson);

            AsyncSttTranscriptResult? rawResult = null;
            if (!request.ForceReextract)
            {
                var cachedRaw = await _repository.GetRawTrackTranscriptCacheAsync(rawCacheKey, ct).ConfigureAwait(false);
                if (cachedRaw is not null)
                {
                    rawResult = JsonSerializer.Deserialize<AsyncSttTranscriptResult>(cachedRaw.ResultJson);
                    if (!string.Equals(cachedRaw.MeetingId, meeting.Id, StringComparison.Ordinal))
                    {
                        await _repository.SaveRawTrackTranscriptCacheAsync(new RawTrackTranscriptCacheEntry
                        {
                            CacheKey = cachedRaw.CacheKey,
                            MeetingId = meeting.Id,
                            Channel = track.Channel,
                            AudioHash = cachedRaw.AudioHash,
                            PrepVersion = cachedRaw.PrepVersion,
                            Provider = cachedRaw.Provider,
                            ModelVersion = cachedRaw.ModelVersion,
                            Language = cachedRaw.Language,
                            EffectiveOptionsJson = cachedRaw.EffectiveOptionsJson,
                            ResultJson = cachedRaw.ResultJson
                        }, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    // Legacy fallback cache check when no new cache key exists yet.
                    var legacyCached = await _repository.GetTrackTranscriptAsync(meeting.Id, track.Channel, ct).ConfigureAwait(false);
                    if (legacyCached is not null)
                    {
                        streams.Add(new ChannelTokenStream(track.Channel, false, legacyCached.Tokens));
                        continue;
                    }
                }
            }

            if (rawResult is null)
            {
                rawResult = await _asyncStt.TranscribeAsync(
                    audioPath,
                    new AsyncSttOptions
                    {
                        Channel = track.Channel,
                        Language = effectiveLanguage,
                        Glossary = glossary,
                        StageProgress = new Progress<string>(message => Notify(meeting.Id, MeetingStatus.Transcribing, message,
                            request.RunId, request.OperationKind, JobProgressStage.Transcribing, null))
                    },
                    new Progress<int>(p => Notify(meeting.Id, MeetingStatus.Transcribing, AppText.Format("Local.Progress", p),
                        request.RunId, request.OperationKind, JobProgressStage.Transcribing, p)),
                    ct).ConfigureAwait(false);

                await _repository.SaveRawTrackTranscriptCacheAsync(new RawTrackTranscriptCacheEntry
                {
                    CacheKey = rawCacheKey,
                    MeetingId = meeting.Id,
                    Channel = track.Channel,
                    AudioHash = audioHash,
                    PrepVersion = TranscriptVersionService.CurrentPrepVersion,
                    Provider = _asyncStt.ProviderName,
                    ModelVersion = snapshot.LocalModelId,
                    Language = effectiveLanguage,
                    EffectiveOptionsJson = effectiveOptsJson,
                    ResultJson = JsonSerializer.Serialize(rawResult)
                }, ct).ConfigureAwait(false);
            }

            var tokens = rawResult.Tokens;
            var alignedResult = rawResult;
            if (snapshot.EnableAutomaticDiarization && _diarizer is not null && tokens.Count > 0)
            {
                int? expectedSpk = snapshot.DiarizationExpectedSpeakers >= 2 ? snapshot.DiarizationExpectedSpeakers : null;
                var diarCacheKey = TranscriptVersionService.ComputeDiarizationCacheKey(
                    rawCacheKey, "sherpa_onnx_v1", snapshot.DiarizationClusterThreshold, expectedSpk);
                var cachedDiar = request.ForceReextract
                    ? null
                    : await _repository.GetDiarizationCacheAsync(diarCacheKey, ct).ConfigureAwait(false);

                IReadOnlyList<DiarizationSegment>? diarSegments = null;
                if (cachedDiar is not null)
                {
                    diarSegments = JsonSerializer.Deserialize<List<DiarizationSegment>>(cachedDiar.SegmentsJson);
                }
                else
                {
                    Notify(meeting.Id, MeetingStatus.Transcribing, AppText.Get("Local.Diarizing"),
                        request.RunId, request.OperationKind, JobProgressStage.Diarizing, null);
                    var diarization = await _diarizer.DiarizeAsync(
                        audioPath,
                        new DiarizationOptions(
                            ExpectedSpeakerCount: expectedSpk,
                            ClusterThreshold: snapshot.DiarizationClusterThreshold,
                            MaxThreads: snapshot.LocalThreads),
                        new Progress<string>(message => Notify(meeting.Id, MeetingStatus.Transcribing, message,
                            request.RunId, request.OperationKind, JobProgressStage.Diarizing, null)),
                        ct).ConfigureAwait(false);

                    if (diarization.Succeeded && diarization.Segments.Count > 0)
                    {
                        diarSegments = diarization.Segments;
                        await _repository.SaveDiarizationCacheAsync(new DiarizationCacheEntry
                        {
                            CacheKey = diarCacheKey,
                            MeetingId = meeting.Id,
                            Channel = track.Channel,
                            RawTranscriptCacheKey = rawCacheKey,
                            DiarizationModel = "sherpa_onnx_v1",
                            ClusterThreshold = snapshot.DiarizationClusterThreshold,
                            ExpectedSpeakerCount = expectedSpk,
                            SegmentsJson = JsonSerializer.Serialize(diarSegments)
                        }, ct).ConfigureAwait(false);
                    }
                    else if (!string.IsNullOrWhiteSpace(diarization.FallbackReason))
                    {
                        diarizationWarning = diarization.FallbackReason;
                        _logger.LogInformation("Diarization fallback for {MeetingId}/{Channel}: {Reason}",
                            meeting.Id, track.Channel, diarization.FallbackReason);
                    }
                }

                if (diarSegments is { Count: > 0 })
                {
                    var aligned = SpeakerDiarizationAligner.Align(tokens, diarSegments, track.Channel);
                    tokens = aligned.Tokens;
                    alignedResult = rawResult with { Tokens = tokens };
                }
            }

            await _repository.SaveTrackTranscriptAsync(meeting.Id, track.Channel, alignedResult, ct).ConfigureAwait(false);
            // Channel/source labels are not anonymous speaker diarization or real-world identity.
            streams.Add(new ChannelTokenStream(track.Channel, false, tokens));
        }
        return (streams, diarizationWarning);
    }

    private async Task ApplyOptionalVoiceProfileSuggestionsAsync(
        IReadOnlyList<RecordedTrackMetadata> tracks,
        IList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        CancellationToken ct)
    {
        if (_voiceProfileService is not { IsEnabled: true, IsSupported: true } || speakers.Count == 0 || segments.Count == 0)
            return;

        try
        {
            var audioByChannel = new Dictionary<AudioChannelKind, float[]>();
            foreach (var spk in speakers)
            {
                if (!string.IsNullOrWhiteSpace(spk.VerifiedDisplayName) || spk.IsUnknownSpeaker)
                    continue;

                var spkSegs = segments
                    .Where(s => s.SpeakerId == spk.Id && !s.IsFiller && !s.IsRedacted && (s.EndMs - s.StartMs) >= VoiceProfileSampleValidator.MinSingleSegmentDurationMs)
                    .OrderByDescending(s => s.EndMs - s.StartMs)
                    .Take(5)
                    .ToList();
                if (spkSegs.Count == 0)
                    continue;

                if (!audioByChannel.TryGetValue(spk.SourceChannel, out var samples))
                {
                    var track = tracks.FirstOrDefault(t => t.Channel == spk.SourceChannel) ?? tracks.FirstOrDefault();
                    var audioPath = track is null ? null : (File.Exists(track.PcmPath) ? track.PcmPath : track.EncodedM4aPath);
                    if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
                        continue;
                    samples = AudioSliceReader.ReadMono16kFloatSamples(audioPath);
                    audioByChannel[spk.SourceChannel] = samples;
                }

                var slices = new List<VoiceSampleSlice>();
                foreach (var seg in spkSegs)
                {
                    var slice = AudioSliceReader.ExtractSlice(samples, seg.StartMs, seg.EndMs);
                    if (slice.Length > 0)
                        slices.Add(new VoiceSampleSlice(seg, slice));
                }
                if (slices.Count == 0)
                    continue;

                var outcome = await _voiceProfileService.SuggestMatchForSpeakerAsync(spk, slices, ct).ConfigureAwait(false);
                if (outcome.Status == VoiceProfileMatchStatus.PossibleMatch &&
                    !string.IsNullOrWhiteSpace(outcome.MatchedProfileId) &&
                    !string.IsNullOrWhiteSpace(outcome.MatchedProfileName))
                {
                    spk.VoiceProfileId = outcome.MatchedProfileId;
                    spk.SuggestedProfileName = outcome.MatchedProfileName;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Optional local voice profile suggestion skipped.");
        }
    }

    private async Task WriteReportAsync(MeetingRecord meeting, JobRequest request, CancellationToken ct)
    {
        var transcript = await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false);
        bool useShortIds = request.PersonalMaskingMap is { Count: > 0 };
        var requestObj = ReportGenerationRequest.FromTranscript(
            meeting,
            transcript.Speakers,
            transcript.Segments,
            personalMaskingMap: request.PersonalMaskingMap,
            useShortSpeakerIds: useShortIds);
        if (requestObj.ActiveSegments.Count == 0)
        {
            await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                AppText.Get("Message049"), ct, runId: request.RunId, op: request.OperationKind,
                stage: JobProgressStage.ReadyForReview).ConfigureAwait(false);
            return;
        }

        var fingerprint = _validator.ComputeInputFingerprint(requestObj);
        var excludedIds = transcript.Segments.Where(s => s.IsExcludedFromReport || s.IsRedacted).Select(s => s.Id).ToArray();
        var providerOptions = _settings.CreateAnalysisProviderOptions();
        var prepared = TranscriptPreparation.Prepare(requestObj);

        if (!string.IsNullOrWhiteSpace(request.ExpectedPreparedViewHash) &&
            !string.Equals(prepared.ViewHash, request.ExpectedPreparedViewHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(AppText.Get("Report.PreviewChangedError"));
        }
        var reasoningEffort = string.IsNullOrWhiteSpace(_settings.OpenAiReasoningEffort) ? "none" : _settings.OpenAiReasoningEffort.Trim();
        var analysisConfig = new AnalysisConfiguration(
            _reportProvider.ModelName,
            _settings.OpenAiApiBaseUrl.TrimEnd('/'),
            ReportPrompt.Version,
            ReportPrompt.SchemaVersion,
            ["tr", "en"],
            providerOptions.Budget.OutputLimit,
            new Dictionary<string, string> { ["reasoning_effort"] = reasoningEffort });
        var analysisIdentity = AnalysisIdentity.Compute(
            prepared,
            analysisConfig,
            excludedIds,
            OpenAiGpt54MiniProvider.BuildSystemPrompt(),
            OpenAiGpt54MiniProvider.BuildStrictReportJsonSchema().ToJsonString());

        var cachedReport = await _repository.GetReportByAnalysisIdentityAsync(meeting.Id, analysisIdentity, ct).ConfigureAwait(false);
        if (cachedReport is not null)
        {
            await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Analysis.CacheHit"), ct,
                runId: request.RunId, op: request.OperationKind, stage: JobProgressStage.Completed).ConfigureAwait(false);
            return;
        }

        var previous = await _repository.GetLatestReportAsync(meeting.Id, ct).ConfigureAwait(false);
        if (!prepared.WasMasked &&
            previous?.InputFingerprint == fingerprint &&
            previous.ModelName == _reportProvider.ModelName &&
            string.IsNullOrWhiteSpace(previous.AnalysisIdentity))
        {
            await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Message050"), ct,
                runId: request.RunId, op: request.OperationKind, stage: JobProgressStage.Completed).ConfigureAwait(false);
            return;
        }

        await SetStatusAsync(meeting, MeetingStatus.Summarizing, AppText.Get("Message051"), ct,
            runId: request.RunId, op: request.OperationKind, stage: JobProgressStage.Summarizing).ConfigureAwait(false);
        ReportGenerationResult generated;
        ProviderUsage? usage = null;
        EstimatedCost? estimatedCost = null;
        string? pricingSnapshotJson = providerOptions.Pricing is { } snapPricing
            ? JsonSerializer.Serialize(snapPricing) : null;
        if (_reportProvider is OpenAiGpt54MiniProvider openAi)
        {
            try
            {
                var execution = await openAi.GenerateAnalysisAsync(requestObj, ct, excludedIds).ConfigureAwait(false);
                generated = execution.Generation;
                analysisIdentity = execution.Identity;
                usage = execution.Usage;
                estimatedCost = execution.UsageBasedEstimatedCost ?? execution.EstimatedMaximumCost;
                await _repository.RecordAnalysisAttemptAsync(new AnalysisAttemptRecord
                {
                    MeetingId = meeting.Id,
                    AnalysisIdentity = analysisIdentity,
                    ConfiguredModel = generated.ModelName,
                    ProviderModel = usage.Model,
                    Outcome = "Succeeded",
                    InputTokens = usage.InputTokens,
                    OutputTokens = usage.OutputTokens,
                    ReasoningTokens = usage.ReasoningTokens,
                    CachedInputTokens = usage.CachedInputTokens,
                    TotalTokens = usage.TotalTokens,
                    EstimatedCostAmount = estimatedCost?.Amount,
                    EstimatedCostCurrency = estimatedCost?.Currency,
                    PricingSnapshotJson = pricingSnapshotJson
                }, ct).ConfigureAwait(false);
            }
            catch (AnalysisProviderException ex) when (ex.Usage is not null)
            {
                var failedCost = providerOptions.Pricing is { } p ? AnalysisCost.FromProvider(ex.Usage, p) : null;
                await _repository.RecordAnalysisAttemptAsync(new AnalysisAttemptRecord
                {
                    MeetingId = meeting.Id,
                    AnalysisIdentity = analysisIdentity,
                    ConfiguredModel = _reportProvider.ModelName,
                    ProviderModel = ex.Usage.Model,
                    Outcome = ex.Kind.ToString(),
                    FailureCodesJson = JsonSerializer.Serialize(ex.ValidationIssues.Select(i => i.Code).Distinct().ToArray()),
                    InputTokens = ex.Usage.InputTokens,
                    OutputTokens = ex.Usage.OutputTokens,
                    ReasoningTokens = ex.Usage.ReasoningTokens,
                    CachedInputTokens = ex.Usage.CachedInputTokens,
                    TotalTokens = ex.Usage.TotalTokens,
                    EstimatedCostAmount = failedCost?.Amount,
                    EstimatedCostCurrency = failedCost?.Currency,
                    PricingSnapshotJson = pricingSnapshotJson
                }, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        else
        {
            generated = await _reportProvider.GenerateBilingualReportAsync(requestObj, ct).ConfigureAwait(false);
        }

        var validation = _validator.ValidateAndSanitize(generated.Report, requestObj, prepared);
        await _repository.SaveReportAsync(new MeetingReportRecord
        {
            MeetingId = meeting.Id,
            Version = (previous?.Version ?? 0) + 1,
            InputFingerprint = fingerprint,
            MeetingType = validation.SanitizedReport.MeetingType,
            ReportJson = JsonSerializer.Serialize(validation.SanitizedReport),
            UnverifiedCount = validation.UnverifiedItemCount,
            ModelName = generated.ModelName,
            AnalysisIdentity = analysisIdentity,
            InputTokens = usage?.InputTokens,
            OutputTokens = usage?.OutputTokens,
            TotalTokens = usage?.TotalTokens,
            CachedInputTokens = usage?.CachedInputTokens,
            EstimatedCostAmount = estimatedCost?.Amount,
            EstimatedCostCurrency = estimatedCost?.Currency,
            EstimatedCostBasis = estimatedCost?.Basis
        }, ct).ConfigureAwait(false);
        await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Message052"), ct,
            runId: request.RunId, op: request.OperationKind, stage: JobProgressStage.Completed, progressPercent: 100).ConfigureAwait(false);
    }

    private async Task SetStatusAsync(
        MeetingRecord meeting,
        MeetingStatus status,
        string message,
        CancellationToken ct,
        string? error = null,
        string? runId = null,
        JobOperationKind op = JobOperationKind.LocalTranscribe,
        JobProgressStage stage = JobProgressStage.Queued,
        int? progressPercent = null)
    {
        await _repository.UpdateMeetingStatusAsync(meeting.Id, status, error, ct).ConfigureAwait(false);
        meeting.Status = status;
        meeting.ErrorMessage = error;
        Notify(meeting.Id, status, message, runId, op, stage, progressPercent);
    }

    private void Notify(
        string meetingId,
        MeetingStatus status,
        string message,
        string? runId = null,
        JobOperationKind op = JobOperationKind.LocalTranscribe,
        JobProgressStage stage = JobProgressStage.Queued,
        int? progressPercent = null)
    {
        var ev = new JobProgressEvent(meetingId, status, message, runId, op, stage, progressPercent);
        _latestProgress[meetingId] = ev;
        ProgressChanged?.Invoke(this, ev);
    }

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
