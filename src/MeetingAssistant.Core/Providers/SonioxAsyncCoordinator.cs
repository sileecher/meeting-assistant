using System.Collections.Concurrent;
using System.Security.Cryptography;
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

        // Check Soniox 300-minute single-file duration limit and open immutable read-locked streams
        // BEFORE any network request so file contents cannot change between hash verification and upload.
        var openedStreams = new Dictionary<AudioChannelKind, FileStream>();
        try
        {
            var verifiedTracks = new List<SonioxAudioTrackInput>(tracks.Count);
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

                var fs = new FileStream(track.LocalAudioPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 64 * 1024, useAsync: true);
                openedStreams[track.Channel] = fs;
                var liveSha256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
                fs.Position = 0;

                if (!string.Equals(liveSha256, track.AudioSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.ConsentMismatch,
                        AppText.Get("Soniox.ConsentChanged"), jobs, streams, 0, false);
                }

                verifiedTracks.Add(track with { AudioSha256 = liveSha256 });
            }

            var model = string.IsNullOrWhiteSpace(options.Consent.Model) ? _settings.SonioxAsyncModel : options.Consent.Model;
            var expectedFingerprint = SonioxConsentBuilder.ComputeConsentFingerprint(
                meeting.Id, verifiedTracks, model, options.Consent.LanguageHints, options.Consent.ContextTerms);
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
            foreach (var track in verifiedTracks.OrderBy(t => t.Channel))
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
                        IsRecoverableIncompleteJob(j));

                    if (existingForChannel is not null)
                    {
                        jobs.Add(existingForChannel);

                        // Case 1: Known remote transcription ID that hasn't been deleted -> resume polling/fetching (ZERO POSTs!)
                        if (!string.IsNullOrWhiteSpace(existingForChannel.RemoteTranscriptionId) && !existingForChannel.TranscriptionDeleted)
                        {
                            var resumed = await ResumeAndFinalizeTrackAsync(existingForChannel, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                            if (!resumed.Succeeded)
                                return new SonioxAsyncRunResult(false, resumed.ErrorKind, resumed.ErrorMessage, jobs, streams,
                                    CountPendingCleanups(jobs), resumed.RequiresReconciliation);
                            streams.Add(resumed.Stream!);
                            continue;
                        }

                        // Case 2: Ambiguous upload or ambiguous/pending create -> NEVER blindly re-POST unless user explicitly authorized duplicate charge!
                        if (existingForChannel.State is RemoteJobState.UploadPending or RemoteJobState.AmbiguousUpload
                            or RemoteJobState.CreatePending or RemoteJobState.AmbiguousCreate)
                        {
                            if (!options.Consent.AllowDuplicateChargeRetry)
                            {
                                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                                    AppText.Get("Soniox.AmbiguousRequiresDecision"), jobs, streams,
                                    CountPendingCleanups(jobs), true);
                            }

                            // User explicitly approved duplicate-charge retry: if file was already uploaded, reuse RemoteFileId without re-uploading!
                            if (!string.IsNullOrWhiteSpace(existingForChannel.RemoteFileId) && !existingForChannel.FileDeleted)
                            {
                                var retriedCreate = await CreateAndFinishFromUploadedFileAsync(existingForChannel, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                                if (!retriedCreate.Succeeded)
                                    return new SonioxAsyncRunResult(false, retriedCreate.ErrorKind, retriedCreate.ErrorMessage, jobs, streams,
                                        CountPendingCleanups(jobs), retriedCreate.RequiresReconciliation);
                                streams.Add(retriedCreate.Stream!);
                                continue;
                            }
                        }

                        // Case 3: File is definitely uploaded on server, but transcription creation never started (Uploaded or CancelledLocally pre-create) -> reuse RemoteFileId (ZERO POST /files!)
                        if (!string.IsNullOrWhiteSpace(existingForChannel.RemoteFileId) && !existingForChannel.FileDeleted)
                        {
                            var fromUploaded = await CreateAndFinishFromUploadedFileAsync(existingForChannel, track, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                            if (!fromUploaded.Succeeded)
                                return new SonioxAsyncRunResult(false, fromUploaded.ErrorKind, fromUploaded.ErrorMessage, jobs, streams,
                                    CountPendingCleanups(jobs), fromUploaded.RequiresReconciliation);
                            streams.Add(fromUploaded.Stream!);
                            continue;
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

                    var verifiedStream = openedStreams[track.Channel];
                    var trackResult = await RunTrackStateMachineAsync(job, track, verifiedStream, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                    if (!trackResult.Succeeded)
                    {
                        return new SonioxAsyncRunResult(
                            false,
                            trackResult.ErrorKind,
                            trackResult.ErrorMessage,
                            jobs,
                            streams,
                            CountPendingCleanups(jobs),
                            trackResult.RequiresReconciliation);
                    }

                    streams.Add(trackResult.Stream!);
                }
                finally
                {
                    _inFlightKeys.TryRemove(lockKey, out _);
                }
            }

            return new SonioxAsyncRunResult(true, SonioxAsyncErrorKind.None, null, jobs, streams, CountPendingCleanups(jobs), false);
        }
        finally
        {
            foreach (var fs in openedStreams.Values)
                await fs.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsRecoverableIncompleteJob(RemoteJobRecord j)
    {
        if (j.State == RemoteJobState.TranscriptSaved)
            return false;

        if (j.State is RemoteJobState.UploadPending or RemoteJobState.AmbiguousUpload
            or RemoteJobState.CreatePending or RemoteJobState.AmbiguousCreate
            or RemoteJobState.Queued or RemoteJobState.Processing or RemoteJobState.Completed)
            return true;

        if (j.State is RemoteJobState.Uploaded or RemoteJobState.CancelledLocally)
        {
            return (!string.IsNullOrWhiteSpace(j.RemoteTranscriptionId) && !j.TranscriptionDeleted)
                || (!string.IsNullOrWhiteSpace(j.RemoteFileId) && !j.FileDeleted);
        }

        // Even if a transient/timeout poll error marked State == Failed, if a known RemoteTranscriptionId
        // exists and was NOT deleted on terminal remote failure, resume polling it rather than re-billing!
        if (j.State == RemoteJobState.Failed &&
            !string.IsNullOrWhiteSpace(j.RemoteTranscriptionId) &&
            !j.TranscriptionDeleted &&
            !string.Equals(j.LastErrorCode, nameof(SonioxAsyncErrorKind.RemoteJobError), StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static int CountPendingCleanups(IEnumerable<RemoteJobRecord> jobs) =>
        jobs.Count(j => j.CleanupState is RemoteCleanupState.Pending or RemoteCleanupState.Failed or RemoteCleanupState.SkippedOffline);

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

        if (meeting is null || options?.Consent is null || !string.Equals(options.Consent.MeetingId, meeting.Id, StringComparison.Ordinal))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.MissingConsent,
                AppText.Get("Soniox.ConsentRequired"), Array.Empty<RemoteJobRecord>(), Array.Empty<ChannelTokenStream>(), 0, false);
        }

        var job = await _repository.GetRemoteJobAsync(remoteJobId, ct).ConfigureAwait(false);
        if (job is null)
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidPayload,
                "Remote job not found.", Array.Empty<RemoteJobRecord>(), Array.Empty<ChannelTokenStream>(), 0, false);
        }

        // Strict cross-meeting, channel, consent-fingerprint, and live audio-digest verification!
        if (!string.Equals(job.MeetingId, meeting.Id, StringComparison.Ordinal) ||
            job.Channel != track.Channel ||
            !string.Equals(job.ConsentFingerprint, options.Consent.ConsentFingerprint, StringComparison.Ordinal))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.ConsentMismatch,
                AppText.Get("Soniox.ConsentChanged"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), false);
        }

        if (string.IsNullOrWhiteSpace(track.LocalAudioPath) || !File.Exists(track.LocalAudioPath))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidAudio,
                AppText.Format("Message044", AppText.Channel(track.Channel)), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), false);
        }

        string liveSha256;
        await using (var fs = new FileStream(track.LocalAudioPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, useAsync: true))
        {
            liveSha256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
        }
        if (!string.Equals(liveSha256, track.AudioSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.ConsentMismatch,
                AppText.Get("Soniox.ConsentChanged"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), false);
        }

        // Verify full meeting track fingerprint when meeting tracks metadata is available.
        var meetingTracks = string.IsNullOrWhiteSpace(meeting.AudioTracksJson)
            ? new List<RecordedTrackMetadata>()
            : (JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new List<RecordedTrackMetadata>());
        var allInputs = meetingTracks.Count > 0
            ? SonioxConsentBuilder.BuildAudioInputs(meetingTracks, meeting.DurationMs)
            : new[] { track with { AudioSha256 = liveSha256 } };
        if (allInputs.All(i => i.Channel != track.Channel))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.InvalidAudio,
                AppText.Format("Message044", AppText.Channel(track.Channel)), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), false);
        }
        var model = string.IsNullOrWhiteSpace(options.Consent.Model) ? job.ModelVersion : options.Consent.Model;
        var expectedFp = SonioxConsentBuilder.ComputeConsentFingerprint(
            meeting.Id, allInputs, model, options.Consent.LanguageHints, options.Consent.ContextTerms);
        if (!string.Equals(expectedFp, job.ConsentFingerprint, StringComparison.Ordinal))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.ConsentMismatch,
                AppText.Get("Soniox.ConsentChanged"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), false);
        }

        var apiKey = _secretStore.LoadSonioxAsyncApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.MissingApiKey,
                AppText.Get("Soniox.MissingKey"), new[] { job }, Array.Empty<ChannelTokenStream>(), 0, false);
        }

        var lockKey = $"{meeting.Id}:{track.Channel}";
        if (!_inFlightKeys.TryAdd(lockKey, 0))
        {
            return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                AppText.Get("Soniox.AlreadyInFlight"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), true);
        }

        try
        {
            if (job.State is RemoteJobState.UploadPending or RemoteJobState.AmbiguousUpload
                or RemoteJobState.CreatePending or RemoteJobState.AmbiguousCreate)
            {
                if (!options.Consent.AllowDuplicateChargeRetry)
                {
                    return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                        AppText.Get("Soniox.AmbiguousRequiresDecision"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), true);
                }

                if (!string.IsNullOrWhiteSpace(job.RemoteFileId) && !job.FileDeleted)
                {
                    var retried = await CreateAndFinishFromUploadedFileAsync(job, track with { AudioSha256 = liveSha256 }, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                    return new SonioxAsyncRunResult(retried.Succeeded, retried.ErrorKind, retried.ErrorMessage,
                        new[] { job }, retried.Stream is not null ? new[] { retried.Stream } : Array.Empty<ChannelTokenStream>(),
                        CountPendingCleanups(new[] { job }), retried.RequiresReconciliation);
                }

                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                    AppText.Get("Soniox.AmbiguousRequiresDecision"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), true);
            }

            if (string.IsNullOrWhiteSpace(job.RemoteTranscriptionId))
            {
                // Uploaded file exists (Uploaded or CancelledLocally pre-create): resume from Create without re-uploading.
                if (job.State is RemoteJobState.Uploaded or RemoteJobState.CancelledLocally &&
                    !string.IsNullOrWhiteSpace(job.RemoteFileId) && !job.FileDeleted)
                {
                    var created = await CreateAndFinishFromUploadedFileAsync(job, track with { AudioSha256 = liveSha256 }, options, apiKey, reportProgress, ct).ConfigureAwait(false);
                    return new SonioxAsyncRunResult(created.Succeeded, created.ErrorKind, created.ErrorMessage,
                        new[] { job }, created.Stream is not null ? new[] { created.Stream } : Array.Empty<ChannelTokenStream>(),
                        CountPendingCleanups(new[] { job }), created.RequiresReconciliation);
                }

                return new SonioxAsyncRunResult(false, SonioxAsyncErrorKind.AmbiguousRemoteState,
                    AppText.Get("Soniox.AmbiguousRequiresDecision"), new[] { job }, Array.Empty<ChannelTokenStream>(), CountPendingCleanups(new[] { job }), true);
            }

            var res = await ResumeAndFinalizeTrackAsync(job, track with { AudioSha256 = liveSha256 }, options, apiKey, reportProgress, ct).ConfigureAwait(false);
            return new SonioxAsyncRunResult(
                res.Succeeded,
                res.ErrorKind,
                res.ErrorMessage,
                new[] { job },
                res.Stream is not null ? new[] { res.Stream } : Array.Empty<ChannelTokenStream>(),
                CountPendingCleanups(new[] { job }),
                res.RequiresReconciliation);
        }
        finally
        {
            _inFlightKeys.TryRemove(lockKey, out _);
        }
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
        Stream verifiedAudioStream,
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
            var fileId = await _client.UploadStreamAsync(
                verifiedAudioStream, Path.GetExtension(track.LocalAudioPath), apiKey, ct).ConfigureAwait(false);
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
        // Guard 1: NEVER delete source file while remote job creation/upload outcome is ambiguous or pending!
        // A server-side transcription may have been created using RemoteFileId even if the response was lost.
        if (job.State is RemoteJobState.UploadPending or RemoteJobState.CreatePending
            or RemoteJobState.AmbiguousUpload or RemoteJobState.AmbiguousCreate)
        {
            job.CleanupState = RemoteCleanupState.Pending;
            await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                "AmbiguousRemoteJob", AppText.Get("Soniox.CleanupDeferredActive"));
        }

        // Guard 2: NEVER delete source file while remote transcription is still active/non-terminal (including local cancel during polling).
        if (!string.IsNullOrWhiteSpace(job.RemoteTranscriptionId) &&
            !job.TranscriptionDeleted &&
            job.State is RemoteJobState.Queued or RemoteJobState.Processing or RemoteJobState.CancelledLocally)
        {
            // Probe remote status first if locally cancelled; only allow cleanup once remote job is terminal!
            if (job.State == RemoteJobState.CancelledLocally)
            {
                try
                {
                    var remoteStatus = await _client.GetTranscriptionStatusAsync(job.RemoteTranscriptionId, apiKey, ct).ConfigureAwait(false);
                    if (remoteStatus.Status is not ("completed" or "error" or "failed"))
                    {
                        job.CleanupState = RemoteCleanupState.Pending;
                        await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                        return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                            "ActiveRemoteJob", AppText.Get("Soniox.CleanupDeferredActive"));
                    }
                }
                catch (SonioxAsyncException ex)
                {
                    job.CleanupState = RemoteCleanupState.Pending;
                    await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                    return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                        ex.ErrorKind.ToString(), AppText.Get("Soniox.CleanupDeferredActive"));
                }
            }
            else
            {
                job.CleanupState = RemoteCleanupState.Pending;
                await _repository.UpsertRemoteJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                return new SonioxCleanupOutcome(job.TranscriptionDeleted, job.FileDeleted, RemoteCleanupState.Pending,
                    "ActiveRemoteJob", AppText.Get("Soniox.CleanupDeferredActive"));
            }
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
