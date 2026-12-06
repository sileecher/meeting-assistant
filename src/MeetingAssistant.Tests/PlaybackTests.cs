using MeetingAssistant.Core.Audio;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ma-playback-" + Guid.NewGuid().ToString("N"));
    public PlaybackTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);
    private string Wave(string name = "sample.wav")
    {
        var path = Path.Combine(_folder, name);
        using var writer = new WaveFileWriter(path, new WaveFormat(16000,16,1));
        writer.Write(new byte[32000],0,32000);
        return path;
    }

    [Fact]
    public void PlaybackTransitionsSeekAndSwitchDisposeWithoutPhysicalOutput()
    {
        var outputs = new List<Output>();
        using var playback = new AudioPlaybackService(() => { var output = new Output(); outputs.Add(output); return output; });
        playback.Load(Wave());
        Assert.Equal(1000, playback.TotalDurationMs);
        playback.Seek(-500); Assert.Equal(0, playback.CurrentPositionMs);
        playback.Play(); Assert.True(playback.IsPlaying);
        playback.Seek(350); playback.Pause(); Assert.False(playback.IsPlaying); Assert.Equal(350, playback.CurrentPositionMs);
        playback.Play(); Assert.True(playback.IsPlaying);
        playback.Seek(long.MaxValue); Assert.Equal(1000, playback.CurrentPositionMs);
        playback.Stop(); Assert.Equal(0, playback.CurrentPositionMs); Assert.False(playback.IsPlaying);
        playback.Load(Wave("second.wav")); Assert.True(outputs[0].Disposed);
        playback.Dispose(); playback.Dispose(); Assert.True(outputs[1].Disposed);
        Assert.Throws<ObjectDisposedException>(() => playback.Load(Path.Combine(_folder,"sample.wav")));
    }

    [Fact]
    public async Task BoundedSampleSurvivesPauseAndResumeAndStopsAtItsEnd()
    {
        var output = new Output();
        using var playback = new AudioPlaybackService(() => output);
        playback.Load(Wave()); playback.SeekAndPlay(100, 300); playback.Pause(); playback.Play();
        output.Source!.Read(new byte[8000], 0, 8000);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.PositionUpdated += (_, p) => { if (!p.IsPlaying && p.PositionMs >= 300) stopped.TrySetResult(); };
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(playback.IsPlaying);
    }

    [Fact]
    public void InvalidRangesRapidCommandsAndCompletionDoNotLeakOutput()
    {
        var output = new Output();
        using var playback = new AudioPlaybackService(() => output);
        playback.Load(Wave());
        playback.SeekAndPlay(-100, -50); Assert.False(playback.IsPlaying);
        playback.SeekAndPlay(long.MaxValue); Assert.False(playback.IsPlaying);
        for (int i = 0; i < 30; i++) { playback.SeekAndPlay(100, 500); playback.Pause(); playback.Stop(); }
        playback.Play(); output.Complete(); Assert.False(playback.IsPlaying);
        playback.Dispose(); Assert.True(output.Disposed);
    }

    [Fact]
    public void MissingCorruptUnsupportedAndFailedInitializationReleaseResources()
    {
        int opens = 0;
        using var playback = new AudioPlaybackService(() => { opens++; return new Output(); });
        Assert.Throws<FileNotFoundException>(() => playback.Load(Path.Combine(_folder, "missing.wav")));
        var corrupt = Path.Combine(_folder, "broken.wav"); File.WriteAllText(corrupt,"corrupt");
        Assert.ThrowsAny<Exception>(() => playback.Load(corrupt));
        var unsupported = Path.Combine(_folder, "sample.bin"); File.WriteAllBytes(unsupported,[1,2]);
        Assert.Throws<NotSupportedException>(() => playback.Load(unsupported)); Assert.Equal(0,opens);
        var output = new Output { FailInit = true };
        using var failed = new AudioPlaybackService(() => output);
        var valid = Wave(); Assert.Throws<InvalidOperationException>(() => failed.Load(valid));
        Assert.True(output.Disposed);
        using var exclusive = File.Open(valid,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    }

    [Fact]
    public async Task StopAndDispose_DoNotDeadlockWhenOutputJoinsPlaybackThreadFiringPlaybackStopped()
    {
        var wav = Wave();
        using var playback = new AudioPlaybackService(() => new ThreadedOutput());
        playback.Load(wav);
        playback.Volume = 0.25f;
        Assert.Equal(0.25f, playback.Volume);
        playback.Play();

        var stopTask = Task.Run(() =>
        {
            playback.Stop();
            playback.Dispose();
        });
        var completed = await Task.WhenAny(stopTask, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(stopTask, completed);
        await stopTask;
    }

    private sealed class ThreadedOutput : IWavePlayer
    {
        private IWaveProvider? _source;
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; } = 1.0f;
        public WaveFormat OutputWaveFormat => _source!.WaveFormat;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public void Init(IWaveProvider waveProvider) => _source = waveProvider;
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop()
        {
            if (PlaybackState == PlaybackState.Stopped) return;
            PlaybackState = PlaybackState.Stopped;
            // Simulate WasapiOut.Stop() joining its background thread which fires PlaybackStopped
            var t = new Thread(() => PlaybackStopped?.Invoke(this, new StoppedEventArgs()));
            t.Start();
            if (!t.Join(TimeSpan.FromSeconds(2)))
                throw new TimeoutException("Deadlock detected in AudioPlaybackService.Stop()");
        }
        public void Dispose() => Stop();
    }

    private sealed class Output : IWavePlayer
    {
        public bool FailInit, Disposed;
        public IWaveProvider? Source;
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; }
        public WaveFormat OutputWaveFormat => Source!.WaveFormat;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public void Init(IWaveProvider waveProvider) { Source=waveProvider; if(FailInit) throw new InvalidOperationException("Synthetic init failure"); }
        public void Play() => PlaybackState=PlaybackState.Playing;
        public void Pause() => PlaybackState=PlaybackState.Paused;
        public void Stop() => PlaybackState=PlaybackState.Stopped;
        public void Complete() { Stop(); PlaybackStopped?.Invoke(this,new(null)); }
        public void Dispose() { Disposed=true; Stop(); }
    }
}
