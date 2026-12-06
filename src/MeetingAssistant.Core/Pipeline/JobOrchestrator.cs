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

public sealed record JobProgressEvent(string MeetingId, MeetingStatus Status, string Message);

public sealed class JobOrchestrator : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secrets;
    private readonly IMeetingRepository _repository;
    private readonly MediaFoundationEncoderService _encoder;
    private readonly IAsyncSttProvider _asyncStt;
    private readonly ISpeakerDiarizer? _diarizer;
    private readonly TranscriptPostProcessor _postProcessor;
    private readonly IReportProvider _reportProvider;
    private readonly ReportValidator _validator;
    private readonly ILogger<JobOrchestrator> _logger;

    private readonly Channel<(string MeetingId, bool RequestReport)> _queue =
        Channel.CreateUnbounded<(string MeetingId, bool RequestReport)>();
    private readonly ConcurrentDictionary<string, byte> _scheduled = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();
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
        ISpeakerDiarizer? diarizer = null)
    {
        _settings = settings;
        _secrets = secrets;
        _repository = repository;
        _encoder = encoder;
        _asyncStt = asyncStt;
        _diarizer = diarizer;
        _postProcessor = postProcessor;
        _reportProvider = reportProvider;
        _validator = validator;
        _logger = logger;
        _workers = Task.WhenAll(Task.Run(RunWorkerAsync), Task.Run(RunWorkerAsync));
    }

    public bool EnqueueMeeting(string meetingId, bool requestReport = false)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_scheduled.TryAdd(meetingId, 0))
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
            else if (meeting.Status is MeetingStatus.Encoding or MeetingStatus.Transcribing or MeetingStatus.Summarizing)
            {
                var status = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined
                    ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded;
                await SetStatusAsync(meeting, status, AppText.Get("Recording.Recovered"), ct,
                    AppText.Get("Recording.Recovered")).ConfigureAwait(false);
            }
            // Startup is local recovery only. A user action resumes provider work.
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
                error: AppText.Get("Message034")).ConfigureAwait(false);
            return false;
        }

        meeting.AudioTracksJson = JsonSerializer.Serialize(tracks);
        meeting.DurationMs = tracks.Max(t => t.TotalSamplesWritten * 1000 / t.SampleRate);
        meeting.Status = MeetingStatus.Recorded;
        meeting.ErrorMessage = AppText.Get("Recording.Recovered");
        await _repository.UpsertMeetingAsync(meeting, ct).ConfigureAwait(false);
        Notify(meeting, AppText.Format("Message035", (tracks.Count)));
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
        if (Volatile.Read(ref _disposed) != 0 || !_scheduled.TryAdd(meetingId, 0))
            return;
        await RunScheduledAsync(meetingId, requestReport, ct).ConfigureAwait(false);
    }

    private async Task RunScheduledAsync(string meetingId, bool requestReport, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        _active[meetingId] = cancel;
        try
        {
            await ProcessCoreAsync(meetingId, requestReport, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            _active.TryRemove(meetingId, out _);
            _scheduled.TryRemove(meetingId, out _);
        }
    }

    public bool CancelMeeting(string meetingId)
    {
        if (!_active.TryGetValue(meetingId, out var cancel)) return false;
        try { cancel.Cancel(); return true; } catch (ObjectDisposedException) { return false; }
    }

    private async Task ProcessCoreAsync(string meetingId, bool requestReport, CancellationToken ct)
    {
        var meeting = await _repository.GetMeetingAsync(meetingId, ct).ConfigureAwait(false);
        if (meeting is null || meeting.Status == MeetingStatus.Live)
            return;

        bool transcriptReady = meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined;
        var access = _secrets.Load();

        try
        {
            if (!transcriptReady)
            {
                var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
                tracks = await PrepareTracksAsync(meeting, tracks, ct).ConfigureAwait(false);
                var streams = await TranscribeTracksAsync(meeting, tracks, ct).ConfigureAwait(false);
                var final = _postProcessor.Process(meeting.Id, streams);
                await _repository.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined,
                    final.Speakers, final.Segments, ct).ConfigureAwait(false);

                transcriptReady = true;
                meeting.TranscriptSource = TranscriptSourceMode.AsyncRefined;
                meeting.Status = final.Segments.All(segment => segment.IsFiller)
                    ? MeetingStatus.NoSpeech : MeetingStatus.TranscriptReady;
                Notify(meeting, meeting.Status == MeetingStatus.NoSpeech
                    ? AppText.Get("Message037")
                    : AppText.Get("Message038"));
            }

            if (meeting.Status == MeetingStatus.NoSpeech ||
                !requestReport)
                return;
            if (!string.IsNullOrWhiteSpace(access.OpenAiApiKey))
                await WriteReportAsync(meeting, ct).ConfigureAwait(false);
            else if (meeting.Status != MeetingStatus.Completed)
                await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                    AppText.Get("Message039"), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var status = transcriptReady ? MeetingStatus.TranscriptReady : MeetingStatus.Recorded;
            await SetStatusAsync(meeting, status, AppText.Get("Transcription.Cancelled"), CancellationToken.None,
                AppText.Get("Transcription.Cancelled")).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Meeting pipeline failed for {MeetingId}", meetingId);
            var status = transcriptReady ? MeetingStatus.TranscriptReady : MeetingStatus.Failed;
            var message = transcriptReady ? AppText.Format("Message040", (ex.Message)) : AppText.Format("Message041", (ex.Message));
            await SetStatusAsync(meeting, status, message, ct, message).ConfigureAwait(false);
        }
    }

    private async Task<List<RecordedTrackMetadata>> PrepareTracksAsync(
        MeetingRecord meeting, IReadOnlyList<RecordedTrackMetadata> tracks, CancellationToken ct)
    {
        if (tracks.Count == 0)
            throw new InvalidDataException(AppText.Get("Message042"));

        if (meeting.Status != MeetingStatus.Transcribing)
            await SetStatusAsync(meeting, MeetingStatus.Encoding, AppText.Get("Message043"), ct).ConfigureAwait(false);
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
        Notify(meeting, AppText.Get("Message045"));
        return usableTracks;
    }

    private async Task<IReadOnlyList<ChannelTokenStream>> TranscribeTracksAsync(
        MeetingRecord meeting, IReadOnlyList<RecordedTrackMetadata> tracks, CancellationToken ct)
    {
        var streams = new List<ChannelTokenStream>();
        foreach (var track in tracks)
        {
            var cached = await _repository.GetTrackTranscriptAsync(meeting.Id, track.Channel, ct).ConfigureAwait(false);
            if (cached is not null)
            {
                streams.Add(new ChannelTokenStream(track.Channel, false, cached.Tokens));
                continue;
            }
            var audioPath = File.Exists(track.PcmPath) ? track.PcmPath : track.EncodedM4aPath!;
            var result = await _asyncStt.TranscribeAsync(
                audioPath,
                new AsyncSttOptions { Channel = track.Channel, Language = meeting.PreferredLanguage,
                    Glossary = JsonSerializer.Deserialize<StructuredGlossary>(meeting.GlossaryJson),
                    StageProgress = new Progress<string>(message => Notify(meeting, message)) },
                new Progress<int>(p => Notify(meeting, AppText.Format("Local.Progress", p))), ct).ConfigureAwait(false);

            var tokens = result.Tokens;
            if (_settings.EnableAutomaticDiarization && _diarizer is not null && tokens.Count > 0)
            {
                var diarization = await _diarizer.DiarizeAsync(
                    audioPath,
                    new DiarizationOptions(
                        ExpectedSpeakerCount: _settings.DiarizationExpectedSpeakers >= 2 ? _settings.DiarizationExpectedSpeakers : null,
                        ClusterThreshold: _settings.DiarizationClusterThreshold,
                        MaxThreads: _settings.LocalThreads),
                    new Progress<string>(message => Notify(meeting, message)),
                    ct).ConfigureAwait(false);

                if (diarization.Succeeded && diarization.Segments.Count > 0)
                {
                    var aligned = SpeakerDiarizationAligner.Align(tokens, diarization.Segments, track.Channel);
                    tokens = aligned.Tokens;
                    result = result with { Tokens = tokens };
                }
                else if (!string.IsNullOrWhiteSpace(diarization.FallbackReason))
                {
                    _logger.LogInformation("Diarization fallback for {MeetingId}/{Channel}: {Reason}",
                        meeting.Id, track.Channel, diarization.FallbackReason);
                }
            }

            await _repository.SaveTrackTranscriptAsync(meeting.Id, track.Channel, result, ct).ConfigureAwait(false);
            // Channel/source labels are not anonymous speaker diarization or real-world identity.
            streams.Add(new ChannelTokenStream(track.Channel, false, tokens));
        }
        return streams;
    }

    private async Task WriteReportAsync(MeetingRecord meeting, CancellationToken ct)
    {
        var transcript = await _repository.GetTranscriptAsync(meeting.Id, ct).ConfigureAwait(false);
        var request = ReportGenerationRequest.FromTranscript(meeting, transcript.Speakers, transcript.Segments);
        if (request.ActiveSegments.Count == 0)
        {
            await SetStatusAsync(meeting, MeetingStatus.TranscriptReady,
                AppText.Get("Message049"), ct).ConfigureAwait(false);
            return;
        }

        var fingerprint = _validator.ComputeInputFingerprint(request);
        var excludedIds = transcript.Segments.Where(s => s.IsExcludedFromReport).Select(s => s.Id).ToArray();
        var providerOptions = _settings.CreateAnalysisProviderOptions();
        var prepared = TranscriptPreparation.Prepare(request);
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
            await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Analysis.CacheHit"), ct).ConfigureAwait(false);
            return;
        }

        var previous = await _repository.GetLatestReportAsync(meeting.Id, ct).ConfigureAwait(false);
        if (previous?.InputFingerprint == fingerprint && previous.ModelName == _reportProvider.ModelName)
        {
            await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Message050"), ct).ConfigureAwait(false);
            return;
        }

        await SetStatusAsync(meeting, MeetingStatus.Summarizing, AppText.Get("Message051"), ct).ConfigureAwait(false);
        ReportGenerationResult generated;
        ProviderUsage? usage = null;
        EstimatedCost? estimatedCost = null;
        string? pricingSnapshotJson = providerOptions.Pricing is { } snapPricing
            ? JsonSerializer.Serialize(snapPricing) : null;
        if (_reportProvider is OpenAiGpt54MiniProvider openAi)
        {
            try
            {
                var execution = await openAi.GenerateAnalysisAsync(request, ct, excludedIds).ConfigureAwait(false);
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
                    // Persist only fixed validator codes, never response text, quotes or credentials.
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
            generated = await _reportProvider.GenerateBilingualReportAsync(request, ct).ConfigureAwait(false);
        }

        var validation = _validator.ValidateAndSanitize(generated.Report, request);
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
        await SetStatusAsync(meeting, MeetingStatus.Completed, AppText.Get("Message052"), ct).ConfigureAwait(false);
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
