using System.Text.Json;
using NAudio.Wave;

namespace MeetingAssistant.Core.Audio;

public sealed record PlaybackPositionEvent(long PositionMs, long TotalDurationMs, bool IsPlaying);

/// <summary>
/// Local NAudio WasapiOut audio playback engine supporting .m4a, .mp3, .wav, and raw crash-safe .pcm + .meta.json files.
/// Supports millisecond seek (click-to-listen on transcript/evidence) and bounded 4-second speaker sample previews.
/// </summary>
public sealed class AudioPlaybackService : IDisposable
{
    private readonly object _lock = new();
    private WaveStream? _reader;
    private FileStream? _rawPcmStream;
    private IWavePlayer? _output;
    private readonly Func<IWavePlayer> _outputFactory;
    private bool _disposed;
    private CancellationTokenSource? _pollCts;
    private long? _stopAtMs;
    private string? _loadedPath;

    public bool IsPlaying { get { lock (_lock) return _output?.PlaybackState == PlaybackState.Playing; } }
    public long TotalDurationMs { get { lock (_lock) return _reader is null ? 0 : (long)_reader.TotalTime.TotalMilliseconds; } }
    public long CurrentPositionMs { get { lock (_lock) return _reader is null ? 0 : (long)_reader.CurrentTime.TotalMilliseconds; } }
    private float _volume = 1.0f;
    public float Volume
    {
        get { lock (_lock) return _volume; }
        set
        {
            float clamped = Math.Clamp(value, 0f, 1f);
            IWavePlayer? output;
            lock (_lock)
            {
                _volume = clamped;
                output = _output;
            }
            if (output is not null)
            {
                try { output.Volume = clamped; } catch { }
            }
        }
    }

    public event EventHandler<PlaybackPositionEvent>? PositionUpdated;

    public AudioPlaybackService() : this(() => new WasapiOut()) { }

    /// <summary>Allows isolated output-device tests without opening physical audio hardware.</summary>
    public AudioPlaybackService(Func<IWavePlayer> outputFactory) => _outputFactory = outputFactory;

    public void Load(string audioPath)
    {
        (IWavePlayer? Output, WaveStream? Reader, FileStream? RawStream) previous;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.Equals(_loadedPath, audioPath, StringComparison.OrdinalIgnoreCase) && _reader is not null)
                return;

            previous = DetachResourcesLocked();
        }
        DisposeDetached(previous);

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!File.Exists(audioPath))
                throw new FileNotFoundException(AppText.Get("Message007"), audioPath);

            if (Path.GetExtension(audioPath).ToLowerInvariant() is not (".pcm" or ".wav" or ".m4a" or ".mp3" or ".mp4"))
                throw new NotSupportedException(AppText.Get("Recording.Unsupported"));

            try
            {
                if (audioPath.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase))
                {
                    var metaPath = Path.ChangeExtension(audioPath, ".meta.json");
                    var format = new WaveFormat(16000, 16, 1);
                    if (File.Exists(metaPath))
                    {
                        var meta = JsonSerializer.Deserialize<PcmTrackMeta>(File.ReadAllText(metaPath));
                        if (meta is not null)
                            format = new WaveFormat(meta.SampleRate, meta.BitsPerSample, meta.Channels);
                    }
                    _rawPcmStream = File.OpenRead(audioPath);
                    _reader = new RawSourceWaveStream(_rawPcmStream, format);
                }
                else if (audioPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    _reader = new WaveFileReader(audioPath);
                }
                else
                {
                    _reader = new MediaFoundationReader(audioPath);
                }

                _output = _outputFactory();
                _output.Init(_reader);
                try { _output.Volume = _volume; } catch { }
                _output.PlaybackStopped += OnPlaybackStopped;
                _loadedPath = audioPath;
            }
            catch
            {
                StopAndUnloadInternal();
                throw;
            }
        }

        PositionUpdated?.Invoke(this, new PlaybackPositionEvent(0, TotalDurationMs, false));
    }

    public void Play()
    {
        lock (_lock)
        {
            if (_output is null || _reader is null)
                return;
            _output.Play();
            StartPositionPollingLocked();
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            _output?.Pause();
            StopPositionPollingLocked();
        }
        PositionUpdated?.Invoke(this, new PlaybackPositionEvent(CurrentPositionMs, TotalDurationMs, false));
    }

    public void TogglePlayPause()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    public void SeekAndPlay(long startMs, long? endMs = null)
    {
        lock (_lock)
        {
            if (_output is null || _reader is null)
                return;

            long clamped = Math.Clamp(startMs, 0, Math.Max(0, TotalDurationMs));
            _reader.CurrentTime = TimeSpan.FromMilliseconds(clamped);
            _stopAtMs = endMs.HasValue ? Math.Clamp(endMs.Value, clamped, TotalDurationMs) : null;
            if (clamped == TotalDurationMs || _stopAtMs == clamped)
            {
                _output.Pause();
                StopPositionPollingLocked();
                return;
            }
            _output.Play();
            StartPositionPollingLocked();
        }
    }

    public void Seek(long positionMs)
    {
        lock (_lock)
        {
            if (_reader is null)
                return;

            long clamped = Math.Clamp(positionMs, 0, Math.Max(0, TotalDurationMs));
            _stopAtMs = null;
            _reader.CurrentTime = TimeSpan.FromMilliseconds(clamped);
        }
        PositionUpdated?.Invoke(this, new PlaybackPositionEvent(CurrentPositionMs, TotalDurationMs, IsPlaying));
    }

    public void Stop()
    {
        IWavePlayer? output;
        lock (_lock)
        {
            _stopAtMs = null;
            output = _output;
            StopPositionPollingLocked();
        }
        // Release _lock BEFORE calling output.Stop(): WasapiOut.Stop() joins its playback thread,
        // which invokes OnPlaybackStopped (acquiring _lock). Calling Stop() under _lock deadlocks.
        try { output?.Stop(); } catch { }
        lock (_lock)
        {
            if (_reader is not null)
                _reader.CurrentTime = TimeSpan.Zero;
        }
        PositionUpdated?.Invoke(this, new PlaybackPositionEvent(0, TotalDurationMs, false));
    }

    private void StartPositionPollingLocked()
    {
        StopPositionPollingLocked();
        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(120));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    long pos;
                    long total;
                    bool playing;
                    bool shouldPause = false;

                    lock (_lock)
                    {
                        if (token.IsCancellationRequested) break;
                        pos = CurrentPositionMs;
                        total = TotalDurationMs;
                        playing = IsPlaying;
                        if (playing && _stopAtMs.HasValue && pos >= _stopAtMs.Value)
                        {
                            _output?.Pause();
                            _stopAtMs = null;
                            playing = false;
                            shouldPause = true;
                        }
                    }

                    PositionUpdated?.Invoke(this, new PlaybackPositionEvent(pos, total, playing));
                    if (shouldPause)
                        break;
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    private void StopPositionPollingLocked()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(sender, _output)) return;
            StopPositionPollingLocked();
            _stopAtMs = null;
        }
        PositionUpdated?.Invoke(this, new PlaybackPositionEvent(CurrentPositionMs, TotalDurationMs, false));
    }

    private (IWavePlayer? Output, WaveStream? Reader, FileStream? RawStream) DetachResourcesLocked()
    {
        StopPositionPollingLocked();
        var output = _output;
        var reader = _reader;
        var raw = _rawPcmStream;
        _output = null;
        _reader = null;
        _rawPcmStream = null;
        _loadedPath = null;
        _stopAtMs = null;
        return (output, reader, raw);
    }

    private void DisposeDetached((IWavePlayer? Output, WaveStream? Reader, FileStream? RawStream) detached)
    {
        if (detached.Output is not null)
        {
            detached.Output.PlaybackStopped -= OnPlaybackStopped;
            try { detached.Output.Stop(); } catch { }
            try { detached.Output.Dispose(); } catch { }
        }
        detached.Reader?.Dispose();
        detached.RawStream?.Dispose();
    }

    private void StopAndUnloadInternal()
    {
        var detached = DetachResourcesLocked();
        DisposeDetached(detached);
    }

    public void Dispose()
    {
        (IWavePlayer? Output, WaveStream? Reader, FileStream? RawStream) detached;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            detached = DetachResourcesLocked();
        }
        // Dispose detached audio resources outside _lock so WasapiOut.Stop() cannot deadlock with OnPlaybackStopped.
        DisposeDetached(detached);
    }
}
