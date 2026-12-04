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
    bool FallbackToSystemLoopbackIfUnsupported = true);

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
    IReadOnlyList<RecordedTrackMetadata> Tracks);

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
    private readonly AudioDeviceWatcher _deviceWatcher;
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

    public bool IsRunning => _isRunning;

    public event EventHandler<AudioChunk>? LiveAudioChunkAvailable;
    public event EventHandler<CaptureHealthEvent>? HealthUpdated;
    public event EventHandler<string>? WarningRaised;
    public event EventHandler? DurationLimitReached;

    public WasapiDualCaptureEngine(
        AppSettings settings,
        AppProcessEnumerator processEnumerator,
        AudioDeviceWatcher deviceWatcher,
        ILogger<WasapiDualCaptureEngine> logger)
    {
        _settings = settings;
        _processEnumerator = processEnumerator;
        _deviceWatcher = deviceWatcher;
        _logger = logger;

        _deviceWatcher.DeviceChanged += OnAudioDeviceChanged;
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
                await CompleteTracksAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StartCaptureAsync(CaptureStartOptions options, CancellationToken ct)
    {
        if (_isRunning)
            throw new InvalidOperationException("Capture session is already running.");

        _activeOptions = options;
        _sessionStartQpc = Stopwatch.GetTimestamp();
        _watchedTargetPid = options.TargetApp?.RootPid;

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
                $"Process Loopback kullanılamıyor (Build {AppProcessEnumerator.CurrentOsBuild} / hedef uygulama yok); standart sistem sesi loopback moduna geçildi.");
            remoteCapturer = new SystemLoopbackTrackCapturer();
        }
        else
        {
            throw new InvalidOperationException("Process Loopback için hedef uygulama seçilmeli ve Windows 11 / Win10 Build 20348+ gereklidir.");
        }

        var pcmPath = Path.Combine(sessionDir, "remote.pcm");
        var writer = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, pcmPath, _sessionStartQpc, enableSilenceGapFill: true);

        AttachTrack(AudioChannelKind.RemoteLoopback, remoteCapturer, writer);
        await remoteCapturer.StartAsync(_sessionStartQpc, ct).ConfigureAwait(false);
    }

    private async Task StartMicCapturerAsync(AudioChannelKind channel, string? deviceId, string sessionDir, CancellationToken ct)
    {
        var micCapturer = new MicrophoneTrackCapturer(channel, deviceId);
        var fileName = channel == AudioChannelKind.Single ? "single.pcm" : "local.pcm";
        var pcmPath = Path.Combine(sessionDir, fileName);
        var writer = new CrashSafePcmWriter(channel, pcmPath, _sessionStartQpc);

        AttachTrack(channel, micCapturer, writer);
        await micCapturer.StartAsync(_sessionStartQpc, ct).ConfigureAwait(false);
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
        }

        // Branch 1: Crash-safe non-blocking disk write off the WASAPI thread.
        if (writer is not null && !writer.TryEnqueue(chunk) && health?.FlagWriteBacklog() == true)
            WarningRaised?.Invoke(this, $"{chunk.Channel} kayıt tamponu doldu. Kayıtta bir kesinti olabilir.");

        // Update health state
        if (health is not null)
            health.RecordChunk(chunk.Pcm16kMonoBytes.Length, chunk.RmsLevel);

        // Branch 2: Real-time live translation fan-out.
        LiveAudioChunkAvailable?.Invoke(this, chunk);
    }

    private void OnTrackCaptureFaulted(object? sender, Exception ex)
    {
        if (sender is not IAudioTrackCapturer capturer)
            return;

        _logger.LogWarning(ex, "Audio capture faulted on channel {Channel}", capturer.Channel);
        WarningRaised?.Invoke(this, $"{capturer.Channel} yakalama kesildi ({ex.Message}); yeniden bağlanmayı deniyor...");

        _ = Task.Run(() => TryRecoverChannelAsync(capturer.Channel));
    }

    private void OnAudioDeviceChanged(object? sender, AudioDeviceChangeEvent e)
    {
        if (!_isRunning)
            return;

        if (e.Reason.StartsWith("DefaultDeviceChanged", StringComparison.Ordinal) ||
            e.Reason.StartsWith("DeviceStateChanged", StringComparison.Ordinal))
        {
            _logger.LogInformation("Core Audio device event during capture: {Reason} ({Flow})", e.Reason, e.Flow);
            WarningRaised?.Invoke(this, $"Ses aygıtı/profili değişti ({e.Reason}); mikrofon akışı yeni formata uyarlanıyor...");
            var micChannel = _activeOptions?.Mode == CaptureMode.MicOnly ? AudioChannelKind.Single : AudioChannelKind.LocalMic;
            _ = Task.Run(() => TryRecoverChannelAsync(micChannel));
        }
    }

    private async Task TryRecoverChannelAsync(AudioChannelKind channel)
    {
        if (!_isRunning || !await _lifecycle.WaitAsync(0).ConfigureAwait(false))
            return;

        try
        {
            if (!_isRunning || _activeOptions is null)
                return;
            await Task.Delay(500).ConfigureAwait(false);
            IAudioTrackCapturer? oldCapturer;
            lock (_stateLock)
            {
                _capturers.TryGetValue(channel, out oldCapturer);
            }

            if (oldCapturer is null)
                return;
            oldCapturer.ChunkCaptured -= OnTrackChunkCaptured;
            oldCapturer.CaptureFaulted -= OnTrackCaptureFaulted;
            await oldCapturer.DisposeAsync().ConfigureAwait(false);

            IAudioTrackCapturer? replacement = null;
            if (oldCapturer is SystemLoopbackTrackCapturer)
                replacement = new SystemLoopbackTrackCapturer();
            else if (channel == AudioChannelKind.RemoteLoopback && _activeOptions.TargetApp is not null)
            {
                var newPid = _processEnumerator.FindRootPidByProcessName(_activeOptions.TargetApp.ProcessName);
                if (newPid.HasValue && AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs())
                {
                    _watchedTargetPid = newPid.Value;
                    replacement = new ProcessLoopbackTrackCapturer(newPid.Value);
                    WarningRaised?.Invoke(this, $"Hedef uygulama ({_activeOptions.TargetApp.ProcessName}) yeni PID {newPid.Value} ile yeniden bağlandı.");
                }
            }
            else if (channel is AudioChannelKind.LocalMic or AudioChannelKind.Single)
            {
                replacement = new MicrophoneTrackCapturer(channel, _activeOptions.MicrophoneDeviceId);
            }

            if (replacement is not null)
            {
                replacement.ChunkCaptured += OnTrackChunkCaptured;
                replacement.CaptureFaulted += OnTrackCaptureFaulted;
                lock (_stateLock)
                {
                    _capturers[channel] = replacement;
                }
                await replacement.StartAsync(_sessionStartQpc).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to recover capture channel {Channel}", channel);
            WarningRaised?.Invoke(this, $"{channel} yeniden bağlanamadı: {ex.Message}");
        }
        finally
        {
            _lifecycle.Release();
        }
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
                                ? $"UYARI: Remote kanal {snap.SecondsSinceLastSignal:F0} sn'dir sessiz — doğru uygulama mı seçili?"
                                : $"UYARI: Mikrofon kanalı {snap.SecondsSinceLastSignal:F0} sn'dir sessiz — mikrofon kapalı/mute olabilir.";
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
                        WarningRaised?.Invoke(this, $"Hedef süreç ({_activeOptions.TargetApp.ProcessName}, PID {_watchedTargetPid}) kapandı; yeni PID aranıyor...");
                        _ = Task.Run(() => TryRecoverChannelAsync(AudioChannelKind.RemoteLoopback));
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
                await _monitorTask.ConfigureAwait(false);
            _monitorCts?.Dispose();
            _monitorCts = null;

            var tracks = await CompleteTracksAsync().ConfigureAwait(false);
            return new CaptureSessionResult(meetingId, _sessionStartQpc, durationMs, tracks);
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
                _logger.LogError(ex, "Audio writer failed for {Path}", w.PcmPath);
                WarningRaised?.Invoke(this, "Bir ses kanalı diske tam yazılamadı. Elde kalan kayıt korunuyor.");
                tracks.AddRange(CrashSafePcmWriter.RecoverTracks(Path.GetDirectoryName(w.PcmPath)!)
                    .Where(track => track.PcmPath == w.PcmPath));
            }
        }
        return tracks;
    }

    public async ValueTask DisposeAsync()
    {
        _deviceWatcher.DeviceChanged -= OnAudioDeviceChanged;
        if (_isRunning)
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
