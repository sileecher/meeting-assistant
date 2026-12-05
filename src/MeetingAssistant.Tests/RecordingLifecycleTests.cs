using System.Diagnostics;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class RecordingLifecycleTests : IAsyncLifetime
{
    private readonly AppSettings _settings = new() { DataDirectory = Path.Combine(Path.GetTempPath(), "ma-lifecycle-" + Guid.NewGuid().ToString("N")) };
    private readonly FakeCapture _capture = new();
    private WasapiDualCaptureEngine _engine = null!;
    public Task InitializeAsync()
    {
        _engine = new WasapiDualCaptureEngine(_settings, new AppProcessEnumerator(), null,
            NullLogger<WasapiDualCaptureEngine>.Instance, (_, _) => _capture);
        return Task.CompletedTask;
    }
    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        if (Directory.Exists(_settings.DataDirectory)) Directory.Delete(_settings.DataDirectory, true);
    }
    private CaptureStartOptions Options() => new("meeting", CaptureMode.MicOnly, null);

    [Fact]
    public async Task DuplicateStartAndConcurrentStopPreserveOneFinalizedRecording()
    {
        await _engine.StartAsync(Options());
        Assert.True(_engine.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.StartAsync(Options()));
        var results = await Task.WhenAll(_engine.StopAsync(), _engine.StopAsync());
        Assert.False(_engine.IsRunning); Assert.Equal(1, _capture.Disposals);
        var track = Assert.Single(Assert.Single(results, r => r.MeetingId == "meeting").Tracks);
        AudioIntegrity.ValidatePcm(track);
        using var exclusive = File.Open(track.PcmPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task InitializationFailureDisposesCaptureAndAllowsFreshSession()
    {
        _capture.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => _engine.StartAsync(Options()));
        Assert.False(_engine.IsRunning); Assert.Equal(1, _capture.Disposals);
        _capture.Fail = false;
        await _engine.StartAsync(new("second", CaptureMode.MicOnly, null));
        await _engine.StopAsync(); Assert.Equal(2, _capture.Disposals);
    }

    [Fact]
    public async Task CancelledInitializationCleansUpWithoutActiveSession()
    {
        using var cancellation = new CancellationTokenSource();
        _capture.OnStart = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _engine.StartAsync(Options(), cancellation.Token));
        Assert.False(_engine.IsRunning); Assert.Equal(1, _capture.Disposals);
    }

    [Fact]
    public async Task CaptureFailureRequestsSafeStopAndRetainsAvailableAudio()
    {
        bool stopRequested = false;
        _engine.RecordingInterrupted += (_, _) => stopRequested = true;
        await _engine.StartAsync(Options()); _capture.Fault();
        Assert.True(stopRequested);
        Assert.Single((await _engine.StopAsync()).Tracks);
        Assert.False(_engine.IsRunning);
    }

    [Fact]
    public async Task ConcurrentWriterCompletionAlwaysWaitsForDrain()
    {
        var path = Path.Combine(_settings.RecordingsDirectory, "writer.pcm");
        var writer = new CrashSafePcmWriter(AudioChannelKind.Single, path, Stopwatch.GetTimestamp(), enableSilenceGapFill: false);
        for (int i = 0; i < 100; i++) Assert.True(writer.TryEnqueue(new(AudioChannelKind.Single, new byte[3200], 0, i * 1600, 0)));
        var completed = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => writer.CompleteAsync()));
        Assert.All(completed, t => Assert.Equal(160000, t.TotalSamplesWritten));
        Assert.False(writer.TryEnqueue(new(AudioChannelKind.Single, [0, 0], 0, 0, 0)));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task InvalidModesAndInactiveStopCannotCreateAnActiveSession()
    {
        Assert.Empty((await _engine.StopAsync()).Tracks);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.StartAsync(new("invalid", CaptureMode.FileImport, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.StartAsync(new("../invalid", CaptureMode.MicOnly, null)));
        Assert.False(_engine.IsRunning); Assert.Equal(0, _capture.Disposals);
    }

    [Fact]
    public async Task InterruptedOddByteTrackSalvagesSamplesWithoutChangingOriginal()
    {
        string folder = Path.Combine(_settings.RecordingsDirectory, "interrupted");
        string original = Path.Combine(folder, "single.pcm");
        await using (var writer = new CrashSafePcmWriter(AudioChannelKind.Single, original, 0, enableSilenceGapFill: false))
            Assert.True(writer.TryEnqueue(new(AudioChannelKind.Single, new byte[3200], 0, 0, 0)));
        using (var append = new FileStream(original, FileMode.Append)) append.WriteByte(42);
        var recovered = Assert.Single(CrashSafePcmWriter.RecoverTracks(folder));
        Assert.NotEqual(original, recovered.PcmPath);
        AudioIntegrity.ValidatePcm(recovered);
        Assert.Equal(3201, new FileInfo(original).Length);
        Assert.Equal(3200, new FileInfo(recovered.PcmPath).Length);
    }

    [Fact]
    public async Task MicrophoneOnlyIgnoresAnUnavailableApplicationLeftInSetup()
    {
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int healthTicks = 0;
        bool interrupted = false;
        _engine.RecordingInterrupted += (_, _) => interrupted = true;
        _engine.HealthUpdated += (_, _) =>
        {
            // Ninth tick occurs after the first target-process check at tick eight.
            if (Interlocked.Increment(ref healthTicks) >= 9) observed.TrySetResult();
        };
        await _engine.StartAsync(new("meeting", CaptureMode.MicOnly,
            new AppTargetInfo(int.MaxValue, "closed-fixture", "Closed fixture", false, null)));
        await observed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(interrupted);
        Assert.True(_engine.IsRunning);
        Assert.False((await _engine.StopAsync()).Interrupted);
    }

    private sealed class FakeCapture : IAudioTrackCapturer
    {
        public bool Fail; public int Disposals; public Action? OnStart;
        public AudioChannelKind Channel => AudioChannelKind.Single;
        public bool IsCapturing { get; private set; }
        public event EventHandler<AudioChunk>? ChunkCaptured;
        public event EventHandler<Exception>? CaptureFaulted;
        public Task StartAsync(long start, CancellationToken ct = default)
        {
            OnStart?.Invoke(); ct.ThrowIfCancellationRequested();
            if (Fail) throw new IOException("Synthetic initialization failure");
            IsCapturing = true;
            ChunkCaptured?.Invoke(this, new(Channel, new byte[3200], start, 0, 0));
            return Task.CompletedTask;
        }
        public void Fault() => CaptureFaulted?.Invoke(this, new IOException("Synthetic disconnection"));
        public Task StopAsync() { IsCapturing = false; return Task.CompletedTask; }
        public async ValueTask DisposeAsync() { Disposals++; await StopAsync(); }
    }
}
