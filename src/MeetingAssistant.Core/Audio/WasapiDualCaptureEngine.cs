using System.Diagnostics;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Audio;

public sealed record CaptureStartOptions(
    string MeetingId,
    CaptureMode Mode,
    AppTargetInfo? TargetApp,
    string? MicrophoneDeviceId = null,
    bool FallbackToSystemLoopbackIfUnsupported = false);

public sealed record ChannelHealthSnapshot(
    AudioChannelKind Channel,
    float VuLevel,
    long TotalBytesCaptured,
    double SecondsSinceLastSignal,
    bool IsSilentAlertActive);

public sealed record CaptureHealthEvent(
    IReadOnlyList<ChannelHealthSnapshot> Channels,
    string? AlertMessage);

public sealed record CaptureSessionResult(
    string MeetingId,
    long StartQpcTicks,
    long DurationMs,
    IReadOnlyList<RecordedTrackMetadata> Tracks,
    bool Interrupted = false);

/// <summary>
/// Central WASAPI dual-channel capture engine:
/// - Runs Process Loopback (Remote) + Microphone (Local) simultaneously on separate tracks
/// - Streams lossless raw PCM to CrashSafePcmWriter (off DataAvailable thread)
/// - Emits 16kHz PCM chunks for real-time translation
/// - Watches target process restart (PID change) and Bluetooth/device changes (IMMNotificationClient)
/// - Tracks per-channel VU levels and raises a 30-second silence health warning
/// </summary>
public sealed class WasapiDualCaptureEngine : IAsyncDisposable
{
    private const float SignalActivityThreshold = 0.004f;

    private readonly AppSettings _settings;
    private readonly AppProcessEnumerator _processEnumerator;
    private readonly AudioDeviceWatcher? _deviceWatcher;
    private readonly Func<AudioChannelKind, string?, IAudioTrackCapturer>? _trackFactory;
    private bool _disposed;
    private readonly ILogger<WasapiDualCaptureEngine> _logger;

    private readonly Dictionary<AudioChannelKind, IAudioTrackCapturer> _capturers = new();
    private readonly Dictionary<AudioChannelKind, CrashSafePcmWriter> _writers = new();
    private readonly Dictionary<AudioChannelKind, ChannelHealthState> _health = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _lifecycle = new(1);

    private CaptureStartOptions? _activeOptions;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private long _sessionStartQpc;
    private int? _watchedTargetPid;
    private volatile bool _isRunning;
    private volatile bool _interrupted;

    public static bool IsProcessLoopbackSupported => AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs();
    public bool IsRunning => _isRunning;
    public long ElapsedDurationMs => _isRunning ? (long)Stopwatch.GetElapsedTime(_sessionStartQpc).TotalMilliseconds : 0;

    public event EventHandler<AudioChunk>? LiveAudioChunkAvailable;
    public event EventHandler<CaptureHealthEvent>? HealthUpdated;
    public event EventHandler<string>? WarningRaised;
    public event EventHandler? DurationLimitReached;
    public event EventHandler? RecordingInterrupted;

    public WasapiDualCaptureEngine(
        AppSettings settings,
        AppProcessEnumerator processEnumerator,
        AudioDeviceWatcher? deviceWatcher,
        ILogger<WasapiDualCaptureEngine> logger,
        Func<AudioChannelKind, string?, IAudioTrackCapturer>? trackFactory = null)
    {
        _settings = settings;
        _processEnumerator = processEnumerator;
        _deviceWatcher = deviceWatcher;
        _logger = logger;

        _trackFactory = trackFactory;
        if (_deviceWatcher is not null) _deviceWatcher.DeviceChanged += OnAudioDeviceChanged;
    }

    public async Task StartAsync(CaptureStartOptions options, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartCaptureAsync(options, ct).ConfigureAwait(false);
        }
        catch
        {
            if (!_isRunning)
            {
                await CompleteTracksAsync().ConfigureAwait(false);
                _activeOptions = null;
            }
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StartCaptureAsync(CaptureStartOptions options, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isRunning)
            throw new InvalidOperationException(AppText.Get("Message018"));

        ct.ThrowIfCancellationRequested();
        if (options.Mode == CaptureMode.FileImport || !Enum.IsDefined(options.Mode) ||
            string.IsNullOrWhiteSpace(options.MeetingId) || Path.GetFileName(options.MeetingId) != options.MeetingId || options.MeetingId is "." or "..")
            throw new InvalidOperationException(AppText.Get("Recording.StartFailed"));
        if (options.Mode != CaptureMode.MicOnly)
        {
            if (options.TargetApp is null) throw new InvalidOperationException(AppText.Get("Message092"));
            try
            {
                using var target = Process.GetProcessById(options.TargetApp.RootPid);
                if (target.HasExited) throw new InvalidOperationException();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { throw new InvalidOperationException(AppText.Get("Recording.TargetUnavailable"), ex); }
        }
        _activeOptions = options;
        _interrupted = false;
        _sessionStartQpc = Stopwatch.GetTimestamp();
        _watchedTargetPid = options.Mode == CaptureMode.MicOnly ? null : options.TargetApp?.RootPid;

        var sessionDir = Path.Combine(_settings.RecordingsDirectory, options.MeetingId);
        Directory.CreateDirectory(sessionDir);

        lock (_stateLock)
        {
            _capturers.Clear();
            _writers.Clear();
            _health.Clear();
        }

        if (options.Mode is CaptureMode.DualLoopbackAndMic or CaptureMode.LoopbackOnly)
        {
            await StartRemoteCapturerAsync(options, sessionDir, ct).ConfigureAwait(false);
        }

        if (options.Mode is CaptureMode.DualLoopbackAndMic or CaptureMode.MicOnly)
        {
            var micChannel = options.Mode == CaptureMode.MicOnly
                ? AudioChannelKind.Single
                : AudioChannelKind.LocalMic;
            await StartMicCapturerAsync(micChannel, options.MicrophoneDeviceId, sessionDir, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        if (_capturers.Values.Any(c => !c.IsCapturing))
            throw new InvalidOperationException(AppText.Get("Recording.StartFailed"));
        _isRunning = true;
        _monitorCts = new CancellationTokenSource();
        _monitorTask = Task.Run(() => HealthAndProcessWatchLoopAsync(_monitorCts.Token), CancellationToken.None);
        _logger.LogInformation("Started WASAPI capture engine for meeting {MeetingId} in mode {Mode}", options.MeetingId, options.Mode);
    }

    private async Task StartRemoteCapturerAsync(CaptureStartOptions options, string sessionDir, CancellationToken ct)
    {
        IAudioTrackCapturer remoteCapturer;

        if (options.TargetApp is not null && AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs())
        {
            remoteCapturer = new ProcessLoopbackTrackCapturer(options.TargetApp.RootPid);
            if (!string.IsNullOrWhiteSpace(options.TargetApp.WarningMessage))
                WarningRaised?.Invoke(this, options.TargetApp.WarningMessage);
        }
        else if (options.FallbackToSystemLoopbackIfUnsupported)
        {
            WarningRaised?.Invoke(
                this,
                AppText.Format("Message019", (AppProcessEnumerator.CurrentOsBuild)));
            remoteCapturer = new SystemLoopbackTrackCapturer();
        }
        else
        {
            throw new InvalidOperationException(AppText.Get("Message020"));
        }

        var pcmPath = Path.Combine(sessionDir, "remote.pcm");
        var writer = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, pcmPath, _sessionStartQpc, enableSilenceGapFill: true);

        AttachTrack(AudioChannelKind.RemoteLoopback, remoteCapturer, writer);
        await remoteCapturer.StartAsync(_sessionStartQpc, ct).ConfigureAwait(false);
    }

    private async Task StartMicCapturerAsync(AudioChannelKind channel, string? deviceId, string sessionDir, CancellationToken ct)
    {
        var micCapturer = _trackFactory?.Invoke(channel, deviceId) ?? new MicrophoneTrackCapturer(channel, deviceId);
        var fileName = channel == AudioChannelKind.Single ? "single.pcm" : "local.pcm";
        var pcmPath = Path.Combine(sessionDir, fileName);
        var writer = new CrashSafePcmWriter(channel, pcmPath, _sessionStartQpc);

        AttachTrack(channel, micCapturer, writer);
        try { await micCapturer.StartAsync(_sessionStartQpc, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException && _trackFactory is null)
        { throw new InvalidOperationException(AppText.Get("Recording.MicrophoneUnavailable"), ex); }
    }

    private void AttachTrack(AudioChannelKind channel, IAudioTrackCapturer capturer, CrashSafePcmWriter writer)
    {
        var health = new ChannelHealthState(channel, DateTimeOffset.UtcNow);
        lock (_stateLock)
        {
            _capturers[channel] = capturer;
            _writers[channel] = writer;
            _health[channel] = health;
        }

        capturer.ChunkCaptured += OnTrackChunkCaptured;
        capturer.CaptureFaulted += OnTrackCaptureFaulted;
    }

    private void OnTrackChunkCaptured(object? sender, AudioChunk chunk)
    {
        CrashSafePcmWriter? writer;
        ChannelHealthState? health;

        lock (_stateLock)
        {
            _writers.TryGetValue(chunk.Channel, out writer);
            _health.TryGetValue(chunk.Channel, out health);
            if (writer is null) return;
            health?.RecordChunk(chunk.Pcm16kMonoBytes.Length, chunk.RmsLevel);
            if (!writer.TryEnqueue(chunk) && health?.FlagWriteBacklog() == true)
                WarningRaised?.Invoke(this, AppText.Format("Message021", AppText.Channel(chunk.Channel)));
        }

        // Branch 2: Real-time live translation fan-out.
        LiveAudioChunkAvailable?.Invoke(this, chunk);
    }

    private void OnTrackCaptureFaulted(object? sender, Exception ex)
    {
        if (sender is not IAudioTrackCapturer capturer)
            return;

        _logger.LogWarning(ex, "Audio capture faulted on channel {Channel}", capturer.Channel);
        WarningRaised?.Invoke(this, AppText.Format("Message022", AppText.Channel(capturer.Channel), (ex.Message)));

        RequestInterruption();
    }

    private void OnAudioDeviceChanged(object? sender, AudioDeviceChangeEvent e)
    {
        if (!_isRunning)
            return;

        bool usesMicrophone = _activeOptions?.Mode is CaptureMode.MicOnly or CaptureMode.DualLoopbackAndMic;
        bool relevantDefault = e.Flow == NAudio.CoreAudioApi.DataFlow.Capture &&
            string.IsNullOrWhiteSpace(_activeOptions?.MicrophoneDeviceId);
        bool relevantDevice = string.IsNullOrWhiteSpace(_activeOptions?.MicrophoneDeviceId) ||
            e.DeviceId == _activeOptions?.MicrophoneDeviceId;
        if (usesMicrophone && ((relevantDefault && e.Reason.StartsWith("DefaultDeviceChanged", StringComparison.Ordinal)) ||
            (relevantDevice && (e.Reason.StartsWith("DeviceStateChanged", StringComparison.Ordinal) || e.Reason == "DeviceRemoved"))))
        {
            _logger.LogInformation("Core Audio device event during capture: {Reason} ({Flow})", e.Reason, e.Flow);
            WarningRaised?.Invoke(this, AppText.Format("Message023", (e.Reason)));
            WarningRaised?.Invoke(this, AppText.Get("Recording.Interrupted"));
            RequestInterruption();
        }
    }

    private void RequestInterruption()
    {
        _interrupted = true;
        RecordingInterrupted?.Invoke(this, EventArgs.Empty);
    }

    private async Task HealthAndProcessWatchLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        TimeSpan durationLimit = _settings.GetMeetingDurationLimit();
        bool limitRaised = false;
        int tickCount = 0;

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                tickCount++;
                bool writerFailed;
                lock (_stateLock) writerFailed = _writers.Values.Any(w => w.Failure is not null);
                if (writerFailed)
                {
                    WarningRaised?.Invoke(this, AppText.Get("Recording.StopFailed"));
                    RequestInterruption();
                    return;
                }
                if (!limitRaised && Stopwatch.GetElapsedTime(_sessionStartQpc) >= durationLimit)
                {
                    limitRaised = true;
                    DurationLimitReached?.Invoke(this, EventArgs.Empty);
                }
                var now = DateTimeOffset.UtcNow;
                var snapshots = new List<ChannelHealthSnapshot>();
                string? alert = null;

                lock (_stateLock)
                {
                    foreach (var state in _health.Values)
                    {
                        var snap = state.BuildSnapshot(now, _settings.HealthSilenceAlertSec);
                        snapshots.Add(snap);
                        if (snap.IsSilentAlertActive)
                        {
                            alert = snap.Channel == AudioChannelKind.RemoteLoopback
                                ? AppText.Format("Message026", (snap.SecondsSinceLastSignal))
                                : AppText.Format("Message027", (snap.SecondsSinceLastSignal));
                        }
                    }
                }

                HealthUpdated?.Invoke(this, new CaptureHealthEvent(snapshots, alert));

                // Check every ~2s if target process exited/restarted (PID changed)
                if (tickCount % 8 == 0 && _watchedTargetPid.HasValue && _activeOptions?.TargetApp is not null)
                {
                    bool exited = false;
                    try
                    {
                        using var p = Process.GetProcessById(_watchedTargetPid.Value);
                        exited = p.HasExited;
                    }
                    catch
                    {
                        exited = true;
                    }

                    if (exited)
                    {
                        WarningRaised?.Invoke(this, AppText.Format("Message028", (_activeOptions.TargetApp.ProcessName), (_watchedTargetPid)));
                        RequestInterruption();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    public async Task<CaptureSessionResult> StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_isRunning || _activeOptions is null)
                return new CaptureSessionResult(string.Empty, 0, 0, Array.Empty<RecordedTrackMetadata>());

            string meetingId = _activeOptions.MeetingId;
            long durationMs = (long)Stopwatch.GetElapsedTime(_sessionStartQpc).TotalMilliseconds;
            _isRunning = false;
            _activeOptions = null;
            _monitorCts?.Cancel();
            if (_monitorTask is not null)
            {
                try { await _monitorTask.ConfigureAwait(false); }
                catch (Exception ex) { _logger.LogWarning(ex, "Capture monitor stopped unexpectedly"); }
            }
            _monitorCts?.Dispose();
            _monitorCts = null;

            var tracks = await CompleteTracksAsync().ConfigureAwait(false);
            return new CaptureSessionResult(meetingId, _sessionStartQpc, durationMs, tracks, _interrupted);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<IReadOnlyList<RecordedTrackMetadata>> CompleteTracksAsync()
    {
        List<IAudioTrackCapturer> capturers;
        List<CrashSafePcmWriter> writers;
        lock (_stateLock)
        {
            capturers = _capturers.Values.ToList();
            writers = _writers.Values.ToList();
            _capturers.Clear();
            _writers.Clear();
        }

        foreach (var cap in capturers)
        {
            cap.ChunkCaptured -= OnTrackChunkCaptured;
            cap.CaptureFaulted -= OnTrackCaptureFaulted;
            try
            {
                await cap.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to stop capture on {Channel}", cap.Channel);
            }
        }

        var tracks = new List<RecordedTrackMetadata>();
        foreach (var w in writers)
        {
            try
            {
                tracks.Add(await w.CompleteAsync().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                _interrupted = true;
                _logger.LogError(ex, "Audio writer failed for {Path}", w.PcmPath);
                WarningRaised?.Invoke(this, AppText.Get("Message029"));
                try
                {
                    tracks.AddRange(CrashSafePcmWriter.RecoverTracks(Path.GetDirectoryName(w.PcmPath)!)
                        .Where(track => track.PcmPath == w.PcmPath));
                }
                catch (Exception recoveryError)
                {
                    _logger.LogWarning(recoveryError, "Track remains on disk for manual recovery");
                }
            }
        }
        return tracks;
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try { _disposed = true; }
        finally { _lifecycle.Release(); }
        if (_deviceWatcher is not null) _deviceWatcher.DeviceChanged -= OnAudioDeviceChanged;
        await StopAsync().ConfigureAwait(false);
    }

    private sealed class ChannelHealthState
    {
        private readonly AudioChannelKind _channel;
        private long _totalBytes;
        private float _latestVu;
        private DateTimeOffset _lastSignalUtc;
        private int _writeBacklogFlagged;

        public ChannelHealthState(AudioChannelKind channel, DateTimeOffset startUtc)
        {
            _channel = channel;
            _lastSignalUtc = startUtc;
        }

        public void RecordChunk(int byteCount, float rms)
        {
            Interlocked.Add(ref _totalBytes, byteCount);
            _latestVu = rms;
            if (rms >= SignalActivityThreshold)
                _lastSignalUtc = DateTimeOffset.UtcNow;
        }

        public bool FlagWriteBacklog() => Interlocked.Exchange(ref _writeBacklogFlagged, 1) == 0;

        public ChannelHealthSnapshot BuildSnapshot(DateTimeOffset now, int alertSec)
        {
            double silentSec = Math.Max(0, (now - _lastSignalUtc).TotalSeconds);
            float vu = _latestVu;
            _latestVu *= 0.65f; // Smooth VU decay between ticks
            return new ChannelHealthSnapshot(
                _channel,
                vu,
                Interlocked.Read(ref _totalBytes),
                silentSec,
                silentSec >= alertSec);
        }
    }
}
