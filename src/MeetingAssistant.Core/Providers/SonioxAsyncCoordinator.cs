using System.Collections.Concurrent;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Durable coordinator for opt-in Soniox Async transcription.
/// Enforces preflight checks, explicit per-meeting consent, double-click idempotency,
/// intent-before-side-effect persistence, bounded backoff+jitter polling, local cancellation safety,
/// two-step remote cleanup (transcription then file), and offline startup recovery.
/// </summary>
public sealed class SonioxAsyncCoordinator
{
    private readonly AppSettings _settings;
    private readonly ISonioxSecretStore _secretStore;
    private readonly IMeetingRepository _repository;
    private readonly SonioxAsyncClient _client;
    private readonly Action<string>? _logWarning;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<double> _jitter;
    private readonly ConcurrentDictionary<string, byte> _inFlightKeys = new(StringComparer.Ordinal);

    public SonioxAsyncCoordinator(
        AppSettings settings,
        ISonioxSecretStore secretStore,
        IMeetingRepository repository,
        SonioxAsyncClient client,
        Action<string>? logWarning = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<double>? jitter = null)
    {
        _settings = settings;
        _secretStore = secretStore;
        _repository = repository;
        _client = client;
        _logWarning = logWarning;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
        _jitter = jitter ?? (() => Random.Shared.NextDouble());
    }

    public async Task<SonioxAsyncRunResult> ExecuteAsync(
        MeetingRecord meeting,
        IReadOnlyList<SonioxAudioTrackInput> tracks,
        SonioxAsyncRunOptions options,
        Action<JobProgressStage, string>? reportProgress = null,
        CancellationToken ct = default)
    {
        var jobs = new List<RemoteJobRecord>();
        var streams = new List<ChannelTokenStream>();

        // 1. Offline mode hard block (zero key lookup, zero network, zero cleanup)
        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.OfflineBlocked,
                AppText.Get("Soniox.OfflineBlocked"), jobs, streams, 0, false);
        }

        // 2. Consent validation
        if (options?.Consent is null || !string.Equals(options.Consent.MeetingId, meeting.Id, StringComparison.Ordinal))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.MissingConsent,
                AppText.Get("Soniox.ConsentRequired"), jobs, streams, 0, false);
        }

        if (tracks.Count == 0)
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidAudio,
                AppText.Get("Message042"), jobs, streams, 0, false);
        }

        // Never send both a mixed file and its constituent channels together.
        if (tracks.Count > 1 && tracks.Any(t => t.Channel == AudioChannelKind.Single))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidAudio,
                AppText.Get("Soniox.MixedTrackConflict"), jobs, streams, 0, false);
        }

        // Check Soniox 300-minute single-file duration limit BEFORE any network request.
        foreach (var track in tracks)
        {
            if (string.IsNullOrWhiteSpace(track.LocalAudioPath) || !File.Exists(track.LocalAudioPath))
            {
                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidAudio,
                    AppText.Format("Message044", AppText.Channel(track.Channel)), jobs, streams, 0, false);
            }
            if (track.DurationMs > SonioxConsentBuilder.MaxSingleFileDurationMs)
            {
                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.DurationLimitExceeded,
                    AppText.Get("Soniox.DurationLimitExceeded"), jobs, streams, 0, false);
            }
        }

        var model = string.IsNullOrWhiteSpace(options.Consent.Model) ? _settings.SonioxAsyncModel : options.Consent.Model;
        var expectedFingerprint = SonioxConsentBuilder.ComputeConsentFingerprint(
            meeting.Id, tracks, model, options.Consent.LanguageHints, options.Consent.ContextTerms);
        if (!string.Equals(expectedFingerprint, options.Consent.ConsentFingerprint, StringComparison.Ordinal))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.ConsentMismatch,
                AppText.Get("Soniox.ConsentChanged"), jobs, streams, 0, false);
        }

        // 3. API key check (separate DPAPI store)
        var apiKey = _secretStore.LoadSonioxAsyncApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.MissingApiKey,
                AppText.Get("Soniox.MissingKey"), jobs, streams, 0, false);
        }

        var runId = string.IsNullOrWhiteSpace(options.RunId) ? Guid.NewGuid().ToString("N") : options.RunId;

        // 4. Process each channel with durable state machine and double-click/duplicate-POST guard.
        foreach (var track in tracks.OrderBy(t => t.Channel))
        {
            var lockKey = $"{meeting.Id}:{track.Channel}";
            if (!_inFlightKeys.TryAdd(lockKey, 0))
            {
                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                    AppText.Get("Soniox.AlreadyInFlight"), jobs, streams, 0, true);
            }

            try
            {
                var existingJobs = await _repository.GetRemoteJobsForMeetingAsync(meeting.Id, ct).ConfigureAwait(false);
                var existingForChannel = existingJobs.FirstOrDefault(j =>
                    j.Channel == track.Channel &&
                    j.ConsentFingerprint == expectedFingerprint &&
                    j.State is RemoteJobState.UploadPending or RemoteJobState.Uploaded or RemoteJobState.CreatePending
                        or RemoteJobState.Queued or RemoteJobState.Processing or RemoteJobState.Completed
                        or RemoteJobState.AmbiguousUpload or RemoteJobState.AmbiguousCreate);

                if (existingForChannel is not null)
                {
                    jobs.Add(existingForChannel);
                    if (existingForChannel.State is RemoteJobState.AmbiguousUpload or RemoteJobState.AmbiguousCreate)
                    {
                        if (!options.Consent.AllowDuplicateChargeRetry)
                        {
                            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                                AppText.Get("Soniox.AmbiguousRequiresDecision"), jobs, streams,
                                jobs.Count(j => j.CleanupState == RemoteCleanupState.Pending), true);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(existingForChannel.RemoteTranscriptionId))
                    {
                        // Safe reconciliation: resume polling known transcription ID without duplicate POST!
                        var resumed = await ResumeAndFinalizeTrackAsync(existingForChannel, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                        if (!resumed.Succeeded)
                            return new SonioxAsyncRunResult(false, resumed.ErrorKind, resumed.ErrorMessage, jobs, streams,
                                jobs.Count(j => j.CleanupState == RemoteCleanupState.Pending), resumed.RequiresReconciliation);
                        streams.Add(resumed.Stream!);
                        continue;
                    }
                    else if (existingForChannel.State == RemoteJobState.UploadPending)
                    {
                        return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                            AppText.Get("Soniox.AmbiguousRequiresDecision"), jobs, streams, 0, true);
                    }
                }

                var job = new RemoteJobRecord
                {
                    Id = Guid.NewGuid().ToString("N"),
                    MeetingId = meeting.Id,
                    RunId = runId,
                    Channel = track.Channel,
                    Provider = "soniox_async",
                    State = RemoteJobState.Preflight,
                    CleanupState = RemoteCleanupState.None,
                    ClientReferenceId = $"run-{runId[..Math.Min(8, runId.Length)]}-{track.Channel.ToString().ToLowerInvariant()}",
                    ConsentFingerprint = expectedFingerprint,
                    ModelVersion = model,
                    LanguageHintsJson = JsonSerializer.Serialize(options.Consent.LanguageHints),
                    AudioDurationMs = track.DurationMs
                };
                jobs.Add(job);

                var trackResult = await RunTrackStateMachineAsync(job, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                if (!trackResult.Succeeded)
                {
                    return new SonioxAsyncRunResult(
                        false,
                        trackResult.ErrorKind,
                        trackResult.ErrorMessage,
                        jobs,
                        streams,
                        jobs.Count(j => j.CleanupState is RemoteCleanupState.Pending or RemoteCleanupState.Failed),
                        trackResult.RequiresReconciliation);
                }

                streams.Add(trackResult.Stream!);
            }
            finally
            {
                _inFlightKeys.TryRemove(lockKey, out _);
            }
        }

        int pendingCleanups = jobs.Count(j => j.CleanupState is RemoteCleanupState.Pending or RemoteCleanupState.Failed or RemoteCleanupState.SkippedOffline);
        return new SonioxAsyncRunResult(true, SonioxAsyncErrorKind.None, null, jobs, streams, pendingCleanups, false);
    }

    public async Task<SonioxAsyncRunResult> ResumePendingJobAsync(
        string remoteJobId,
        MeetingRecord meeting,
        SonioxAudioTrackInput track,
        SonioxAsyncRunOptions options,
        Action<JobProgressStage, string>? reportProgress = null,
        CancellationToken ct = default)
    {
        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.OfflineBlocked,
                AppText.Get("Soniox.OfflineBlocked"), Array.Empty<RemoteJobRecord>(), Array.Empty<ChannelTokenStream>(), 0, false);
        }

        var job = await _repository.GetRemoteJobAsync(remoteJobId, ct).ConfigureAwait(false);
        if (job is null)
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidPayload,
                "Remote job not found.", Array.Empty<RemoteJobRecord>(), Array.Empty<ChannelTokenStream>(), 0, false);
        }

        var apiKey = _secretStore.LoadSonioxAsyncApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.MissingApiKey,
                AppText.Get("Soniox.MissingKey"), new[] { job }, Array.Empty<ChannelTokenStream>(), 0, false);
        }

        if (job.State is RemoteJobState.AmbiguousUpload or RemoteJobState.AmbiguousCreate)
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                AppText.Get("Soniox.AmbiguousRequiresDecision"), new[] { job }, Array.Empty<ChannelTokenStream>(), 0, true);
        }

        if (string.IsNullOrWhiteSpace(job.RemoteTranscriptionId))
        {
            // Uploaded file exists but transcription was never created: resume from Create without re-uploading.
            if (job.State == RemoteJobState.Uploaded && !string.IsNullOrWhiteSpace(job.RemoteFileId))
            {
                var created = await CreateAndFinishFromUploadedFileAsync(job, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                return new SonioxAsyncRunResult(created.Succeeded, created.ErrorKind, created.ErrorMessage,
                    new[] { job }, created.Stream is not null ? new[] { created.Stream } : Array.Empty<ChannelTokenStream>(),
                    job.CleanupState == RemoteCleanupState.Pending ? 1 : 0, created.RequiresReconciliation);
            }

            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                AppText.Get("Soniox.AmbiguousRequiresDecision"), new[] { job }, Array.Empty<ChannelTokenStream>(), 0, true);
        }

        var res = await ResumeAndFinalizeTrackAsync(job, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
        return new SonioxAsyncRunResult(
            res.Succeeded,
            res.ErrorKind,
            res.ErrorMessage,
            new[] { job },
            res.Stream is not null ? new[] { res.Stream } : Array.Empty<ChannelTokenStream>(),
            job.CleanupState == RemoteCleanupState.Pending ? 1 : 0,
            res.RequiresReconciliation);
    }

    /// <summary>
    /// Explicitly cleans up remote copies for a specific verified job record.
    /// Deletes transcription first, then source file. Never scans or bulk-deletes unrelated account resources.
    /// </summary>
    public async Task<SonioxCleanupOutcome> CleanupRemoteJobAsync(string remoteJobId, CancellationToken ct = default)
    {
        var job = await _repository.GetRemoteJobAsync(remoteJobId, ct).ConfigureAwait(false);
        if (job is null)
            return new SonioxCleanupOutcome(false, false, RemoteCleanupState.None, "NotFound", "Remote job not found.");

        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            job.CleanupState = RemoteCleanupState.SkippedOffline;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.SkippedOffline,
                "OfflineBlocked", AppText.Get("Soniox.OfflineBlocked"));
        }

        var apiKey = _secretStore.LoadSonioxAsyncApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            job.CleanupState = RemoteCleanupState.Pending;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                "MissingApiKey", AppText.Get("Soniox.MissingKey"));
        }

        return await PerformTwoStepCleanupAsync(job, apiKey, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Offline startup recovery: inspects persisted remote jobs without making any network calls.
    /// </summary>
    public Task<IReadOnlyList<RemoteJobRecord>> GetPendingRecoveryJobsAsync(CancellationToken ct = default) =>
        _repository.GetPendingRemoteJobsAsync(ct);

    private sealed record TrackExecutionResult(
        bool Succeeded,
        SonioxAsyncErrorKind ErrorKind,
        string? ErrorMessage,
        ChannelTokenStream? Stream,
        bool RequiresReconciliation = false);

    private async Task<TrackExecutionResult> RunTrackStateMachineAsync(
        RemoteJobRecord job,
        SonioxAudioTrackInput track,
        SonioxAsyncRunOptions options,
        string apiKey,
        Action<JobProgressStage, string>? reportProgress,
        CancellationToken ct)
    {
        // Step A: Record UploadPending intent BEFORE POST /files
        job.State = RemoteJobState.UploadPending;
        await _repository.UpsertRemoteJobAsync(job, ct).ConfigureAwait(false);
        reportProgress?.Invoke(JobProgressStage.Uploading, AppText.Get("Soniox.StageUploading"));

        try
        {
            var fileId = await _client.UploadFileAsync(track.LocalAudioPath, apiKey, ct).ConfigureAwait(false);
            job.RemoteFileId = fileId;
            job.State = RemoteJobState.Uploaded;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Upload may or may not have completed on server if cancelled mid-flight.
            job.State = RemoteJobState.AmbiguousUpload;
            job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
            job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, true);
        }
        catch (SonioxAsyncException ex)
        {
            if (ex.ErrorKind is SonioxAsyncErrorKind.Timeout or SonioxAsyncErrorKind.TransientServer)
            {
                job.State = RemoteJobState.AmbiguousUpload;
                job.LastErrorCode = ex.ErrorKind.ToString();
                job.LastErrorMessage = AppText.Get("Soniox.AmbiguousUpload");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState, job.LastErrorMessage, null, true);
            }

            job.State = RemoteJobState.Failed;
            job.LastErrorCode = ex.ErrorKind.ToString();
            job.LastErrorMessage = MapUserError(ex.ErrorKind);
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, ex.ErrorKind, job.LastErrorMessage, null, false);
        }

        // Check if cancelled right after upload succeeded (creation definitely did NOT start):
        // safe to clean up ONLY the uploaded file.
        if (ct.IsCancellationRequested)
        {
            job.State = RemoteJobState.CancelledLocally;
            job.CleanupState = RemoteCleanupState.Pending;
            job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
            job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            await PerformTwoStepCleanupAsync(job, apiKey, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, false);
        }

        return await CreateAndFinishFromUploadedFileAsync(job, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
    }

    private async Task<TrackExecutionResult> CreateAndFinishFromUploadedFileAsync(
        RemoteJobRecord job,
        SonioxAudioTrackInput track,
        SonioxAsyncRunOptions options,
        string apiKey,
        Action<JobProgressStage, string>? reportProgress,
        CancellationToken ct)
    {
        // Step B: Record CreatePending intent BEFORE POST /transcriptions
        job.State = RemoteJobState.CreatePending;
        await _repository.UpsertRemoteJobAsync(job, ct).ConfigureAwait(false);
        reportProgress?.Invoke(JobProgressStage.RemoteQueued, AppText.Get("Soniox.StageCreating"));

        try
        {
            var transcriptionId = await _client.CreateTranscriptionAsync(
                job.RemoteFileId!,
                job.ModelVersion,
                options.Consent.LanguageHints,
                options.Consent.ContextTerms,
                job.ClientReferenceId,
                apiKey,
                ct).ConfigureAwait(false);
            job.RemoteTranscriptionId = transcriptionId;
            job.State = RemoteJobState.Queued;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.State = RemoteJobState.AmbiguousCreate;
            job.CleanupState = RemoteCleanupState.Pending;
            job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
            job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, true);
        }
        catch (SonioxAsyncException ex)
        {
            if (ex.ErrorKind is SonioxAsyncErrorKind.Timeout or SonioxAsyncErrorKind.TransientServer)
            {
                job.State = RemoteJobState.AmbiguousCreate;
                job.CleanupState = RemoteCleanupState.Pending;
                job.LastErrorCode = ex.ErrorKind.ToString();
                job.LastErrorMessage = AppText.Get("Soniox.AmbiguousCreate");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState, job.LastErrorMessage, null, true);
            }

            // Definite rejection (e.g., 400/401/402) means transcription was NOT created; clean up uploaded file.
            job.State = RemoteJobState.Failed;
            job.CleanupState = RemoteCleanupState.Pending;
            job.LastErrorCode = ex.ErrorKind.ToString();
            job.LastErrorMessage = MapUserError(ex.ErrorKind);
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            if (ex.ErrorKind is not SonioxAsyncErrorKind.Unauthorized)
                await PerformTwoStepCleanupAsync(job, apiKey, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, ex.ErrorKind, job.LastErrorMessage, null, false);
        }

        return await ResumeAndFinalizeTrackAsync(job, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
    }

    private async Task<TrackExecutionResult> ResumeAndFinalizeTrackAsync(
        RemoteJobRecord job,
        SonioxAudioTrackInput track,
        SonioxAsyncRunOptions options,
        string apiKey,
        Action<JobProgressStage, string>? reportProgress,
        CancellationToken ct)
    {
        var initialDelay = options.InitialPollDelay ?? TimeSpan.FromSeconds(1);
        var maxDelay = options.MaxPollDelay ?? TimeSpan.FromSeconds(15);
        int maxPolls = Math.Max(1, options.MaxPollAttempts);

        // Step C: Bounded polling with Retry-After and exponential backoff + jitter on 429/5xx.
        int transientRetries = 0;
        const int maxTransientRetries = 6;
        for (int attempt = 0; attempt < maxPolls; attempt++)
        {
            if (ct.IsCancellationRequested)
            {
                // Local cancel only: remote job may still be active; NEVER delete source file while active.
                job.State = RemoteJobState.CancelledLocally;
                job.CleanupState = RemoteCleanupState.Pending;
                job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
                job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, false);
            }

            SonioxRemoteTranscriptionStatus status;
            try
            {
                status = await _client.GetTranscriptionStatusAsync(job.RemoteTranscriptionId!, apiKey, ct).ConfigureAwait(false);
                transientRetries = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                job.State = RemoteJobState.CancelledLocally;
                job.CleanupState = RemoteCleanupState.Pending;
                job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
                job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, false);
            }
            catch (SonioxAsyncException ex) when (ex.ErrorKind is SonioxAsyncErrorKind.RateLimited or SonioxAsyncErrorKind.TransientServer or SonioxAsyncErrorKind.Timeout)
            {
                transientRetries++;
                if (transientRetries > maxTransientRetries)
                {
                    job.LastErrorCode = ex.ErrorKind.ToString();
                    job.LastErrorMessage = MapUserError(ex.ErrorKind);
                    await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                    return new TrackExecutionResult(false, ex.ErrorKind, job.LastErrorMessage, null, false);
                }

                var wait = ComputeBackoffDelay(initialDelay, maxDelay, transientRetries, ex.RetryAfter);
                await _delay(wait, ct).ConfigureAwait(false);
                continue;
            }
            catch (SonioxAsyncException ex)
            {
                job.State = RemoteJobState.Failed;
                job.LastErrorCode = ex.ErrorKind.ToString();
                job.LastErrorMessage = MapUserError(ex.ErrorKind);
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, ex.ErrorKind, job.LastErrorMessage, null, false);
            }

            if (status.Status == "completed")
            {
                job.State = RemoteJobState.Completed;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                break;
            }
            if (status.Status is "error" or "failed")
            {
                job.State = RemoteJobState.Failed;
                job.CleanupState = RemoteCleanupState.Pending;
                job.LastErrorCode = nameof(SonioxAsyncErrorKind.RemoteJobError);
                job.LastErrorMessage = AppText.Get("Soniox.RemoteJobFailed");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                // Terminal remote error: safe to attempt two-step cleanup (transcription then file).
                await PerformTwoStepCleanupAsync(job, apiKey, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.RemoteJobError, job.LastErrorMessage, null, false);
            }

            job.State = status.Status == "processing" ? RemoteJobState.Processing : RemoteJobState.Queued;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            reportProgress?.Invoke(
                job.State == RemoteJobState.Processing ? JobProgressStage.RemoteProcessing : JobProgressStage.RemoteQueued,
                job.State == RemoteJobState.Processing ? AppText.Get("Soniox.StageProcessing") : AppText.Get("Soniox.StageQueued"));

            if (attempt == maxPolls - 1)
            {
                job.LastErrorCode = nameof(SonioxAsyncErrorKind.Timeout);
                job.LastErrorMessage = AppText.Get("Soniox.PollTimeout");
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new TrackExecutionResult(false, SonioxAsyncErrorKind.Timeout, job.LastErrorMessage, null, false);
            }

            var pollWait = ComputeBackoffDelay(initialDelay, maxDelay, Math.Min(attempt, 4), null);
            await _delay(pollWait, ct).ConfigureAwait(false);
        }

        // Step D: Fetch transcript & persist raw Soniox tokens locally BEFORE cleanup.
        reportProgress?.Invoke(JobProgressStage.FetchingTranscript, AppText.Get("Soniox.StageFetching"));
        SonioxRemoteTranscriptPayload payload;
        try
        {
            payload = await _client.GetTranscriptAsync(job.RemoteTranscriptionId!, track.Channel, apiKey, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.State = RemoteJobState.CancelledLocally;
            job.LastErrorCode = nameof(SonioxAsyncErrorKind.CancelledLocally);
            job.LastErrorMessage = AppText.Get("Soniox.CancelledLocalOnly");
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, SonioxAsyncErrorKind.CancelledLocally, job.LastErrorMessage, null, false);
        }
        catch (SonioxAsyncException ex)
        {
            job.LastErrorCode = ex.ErrorKind.ToString();
            job.LastErrorMessage = MapUserError(ex.ErrorKind);
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new TrackExecutionResult(false, ex.ErrorKind, job.LastErrorMessage, null, false);
        }

        // Persist raw Soniox result in content-addressed raw_stt_cache (for offline local regrouping).
        var effectiveOptsJson = JsonSerializer.Serialize(new
        {
            languageHints = options.Consent.LanguageHints,
            contextTerms = options.Consent.ContextTerms
        });
        var cacheKey = TranscriptVersionService.ComputeRawSttCacheKey(
            track.AudioSha256,
            track.Channel,
            TranscriptVersionService.CurrentPrepVersion,
            "soniox_async",
            job.ModelVersion,
            options.Consent.LanguageHints.Count == 0 ? "auto" : string.Join(",", options.Consent.LanguageHints),
            effectiveOptsJson);

        var sttResult = new AsyncSttTranscriptResult(job.RemoteTranscriptionId!, payload.Tokens, payload.FullText);
        await _repository.SaveRawTrackTranscriptCacheAsync(new RawTrackTranscriptCacheEntry
        {
            CacheKey = cacheKey,
            MeetingId = job.MeetingId,
            Channel = track.Channel,
            AudioHash = track.AudioSha256,
            PrepVersion = TranscriptVersionService.CurrentPrepVersion,
            Provider = "soniox_async",
            ModelVersion = job.ModelVersion,
            Language = options.Consent.LanguageHints.Count == 0 ? "auto" : string.Join(",", options.Consent.LanguageHints),
            EffectiveOptionsJson = effectiveOptsJson,
            ResultJson = JsonSerializer.Serialize(sttResult)
        }, CancellationToken.None).ConfigureAwait(false);

        job.State = RemoteJobState.TranscriptSaved;
        job.CleanupState = RemoteCleanupState.Pending;
        job.LastErrorCode = null;
        job.LastErrorMessage = null;
        await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);

        // Step E: Two-step remote cleanup (transcription first, then file).
        // Cleanup errors NEVER invalidate the already-saved local transcript!
        reportProgress?.Invoke(JobProgressStage.CleaningUp, AppText.Get("Soniox.StageCleaningUp"));
        await PerformTwoStepCleanupAsync(job, apiKey, CancellationToken.None).ConfigureAwait(false);

        var stream = new ChannelTokenStream(track.Channel, IsSingleLocalUser: false, payload.Tokens);
        return new TrackExecutionResult(true, SonioxAsyncErrorKind.None, null, stream, false);
    }

    private async Task<SonioxCleanupOutcome> PerformTwoStepCleanupAsync(
        RemoteJobRecord job, string apiKey, CancellationToken ct)
    {
        // Guard: NEVER delete source file while remote transcription is still active/non-terminal.
        if (!string.IsNullOrWhiteSpace(job.RemoteTranscriptionId) &&
            job.State is RemoteJobState.Queued or RemoteJobState.Processing or RemoteJobState.CreatePending)
        {
            job.CleanupState = RemoteCleanupState.Pending;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                "ActiveRemoteJob", AppText.Get("Soniox.CleanupDeferredActive"));
        }

        // Step 1: Delete remote transcription first.
        if (!string.IsNullOrWhiteSpace(job.RemoteTranscriptionId) && !job.TranscriptionDeleted)
        {
            try
            {
                await _client.DeleteTranscriptionAsync(job.RemoteTranscriptionId, apiKey, ct).ConfigureAwait(false);
                job.TranscriptionDeleted = true;
                job.CleanupState = string.IsNullOrWhiteSpace(job.RemoteFileId) || job.FileDeleted
                    ? RemoteCleanupState.Completed
                    : RemoteCleanupState.TranscriptionDeleted;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SonioxAsyncException ex)
            {
                _logWarning?.Invoke($"Soniox remote transcription cleanup pending for job {job.Id}: {ex.ErrorKind}");
                job.CleanupState = RemoteCleanupState.Pending;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new SonioxCleanupOutcome(false, job.FileDeleted, RemoteCleanupState.Pending, ex.ErrorKind.ToString(), ex.Message);
            }
        }

        // Step 2: Delete uploaded file ONLY after transcription is deleted (or never existed).
        if (!string.IsNullOrWhiteSpace(job.RemoteFileId) && !job.FileDeleted)
        {
            bool canDeleteFile = string.IsNullOrWhiteSpace(job.RemoteTranscriptionId) || job.TranscriptionDeleted;
            if (!canDeleteFile)
            {
                job.CleanupState = RemoteCleanupState.Pending;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new SonioxCleanupOutcome(job.TranscriptionDeleted, false, RemoteCleanupState.Pending,
                    "TranscriptionNotDeleted", "Source file cannot be deleted before transcription is deleted.");
            }

            try
            {
                await _client.DeleteFileAsync(job.RemoteFileId, apiKey, ct).ConfigureAwait(false);
                job.FileDeleted = true;
                job.CleanupState = RemoteCleanupState.Completed;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SonioxAsyncException ex)
            {
                _logWarning?.Invoke($"Soniox remote file cleanup pending for job {job.Id}: {ex.ErrorKind}");
                job.CleanupState = RemoteCleanupState.Pending;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new SonioxCleanupOutcome(job.TranscriptionDeleted, false, RemoteCleanupState.Pending, ex.ErrorKind.ToString(), ex.Message);
            }
        }

        if ((string.IsNullOrWhiteSpace(job.RemoteTranscriptionId) || job.TranscriptionDeleted) &&
            (string.IsNullOrWhiteSpace(job.RemoteFileId) || job.FileDeleted))
        {
            job.CleanupState = RemoteCleanupState.Completed;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
        }

        return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, job.CleanupState);
    }

    private TimeSpan ComputeBackoffDelay(TimeSpan initial, TimeSpan max, int attempt, TimeSpan? retryAfter)
    {
        if (retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero)
            return retryAfter.Value > max ? max : retryAfter.Value;

        double expMs = initial.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 6));
        double cappedMs = Math.Min(expMs, max.TotalMilliseconds);
        // Bounded jitter in [0.75, 1.25]
        double jitterFactor = 0.75 + (Math.Clamp(_jitter(), 0.0, 1.0) * 0.50);
        return TimeSpan.FromMilliseconds(Math.Max(1, cappedMs * jitterFactor));
    }

    private static string MapUserError(SonioxAsyncErrorKind kind) => kind switch
    {
        SonioxAsyncErrorKind.OfflineBlocked => AppText.Get("Soniox.OfflineBlocked"),
        SonioxAsyncErrorKind.Unauthorized => AppText.Get("Soniox.ErrorUnauthorized"),
        SonioxAsyncErrorKind.InsufficientBalance => AppText.Get("Soniox.ErrorBalance"),
        SonioxAsyncErrorKind.RateLimited => AppText.Get("Soniox.ErrorRateLimited"),
        SonioxAsyncErrorKind.Timeout => AppText.Get("Soniox.PollTimeout"),
        SonioxAsyncErrorKind.DurationLimitExceeded => AppText.Get("Soniox.DurationLimitExceeded"),
        SonioxAsyncErrorKind.MissingApiKey => AppText.Get("Soniox.MissingKey"),
        _ => AppText.Get("Soniox.RemoteJobFailed")
    };
}
