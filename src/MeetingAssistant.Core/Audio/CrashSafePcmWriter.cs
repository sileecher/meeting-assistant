using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using MeetingAssistant.Core.Models;
using NAudio.Wave;

namespace MeetingAssistant.Core.Audio;

public sealed record PcmTrackMeta(
    AudioChannelKind Channel,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long StartQpcTicks,
    long QpcFrequency);

/// <summary>
/// Crash-safe asynchronous PCM disk writer decoupled from audio capture threads via Channel&lt;AudioChunk&gt;.
/// Writes headerless PCM with a sidecar and aligns captured chunks to the session clock.
/// </summary>
public sealed class CrashSafePcmWriter : IAsyncDisposable
{
    private const int BytesPerSample = 2; // 16-bit mono
    private const int SilenceGapFillThresholdMs = 150;

    private readonly AudioChannelKind _channelKind;
    private readonly string _pcmPath;
    private readonly string _metaPath;
    private readonly int _sampleRate;
    private readonly long _startQpcTicks;
    private readonly bool _enableSilenceGapFill;
    private readonly Channel<AudioChunk> _channel;
    private readonly Task _writerTask;
    private long _totalSamplesWritten;
    private bool _completed;

    public string PcmPath => _pcmPath;
    public string MetaPath => _metaPath;
    public long TotalSamplesWritten => Interlocked.Read(ref _totalSamplesWritten);
    public double TotalDriftCorrectionMs { get; private set; }

    public CrashSafePcmWriter(
        AudioChannelKind channelKind,
        string pcmPath,
        long startQpcTicks,
        int sampleRate = 16000,
        bool enableSilenceGapFill = true)
    {
        _channelKind = channelKind;
        _pcmPath = pcmPath;
        _metaPath = Path.ChangeExtension(pcmPath, ".meta.json");
        _sampleRate = sampleRate;
        _startQpcTicks = startQpcTicks;
        _enableSilenceGapFill = enableSilenceGapFill;

        var dir = Path.GetDirectoryName(_pcmPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        WriteMetaFile();

        _channel = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        _writerTask = Task.Run(WriterLoopAsync);
    }

    /// <summary>
    /// Non-blocking enqueue safe to call from WASAPI DataAvailable threads.
    /// </summary>
    public bool TryEnqueue(AudioChunk chunk) => _channel.Writer.TryWrite(chunk);

    private void WriteMetaFile()
    {
        var meta = new PcmTrackMeta(
            _channelKind,
            _sampleRate,
            Channels: 1,
            BitsPerSample: 16,
            _startQpcTicks,
            Stopwatch.Frequency);

        var temporaryMetaPath = _metaPath + ".tmp";
        File.WriteAllText(temporaryMetaPath, JsonSerializer.Serialize(meta));
        File.Move(temporaryMetaPath, _metaPath, overwrite: true);
    }

    private async Task WriterLoopAsync()
    {
        await using var fs = new FileStream(
            _pcmPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 64 * 1024,
            useAsync: true);

        var silenceScratch = new byte[16 * 1024];
        int chunksSinceFlush = 0;
        long? previousSourceEnd = null;

        await foreach (var chunk in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (chunk.Pcm16kMonoBytes.Length == 0)
                continue;

            int incomingSamples = chunk.Pcm16kMonoBytes.Length / BytesPerSample;

            // Keep startup and device restarts on the session timeline. Small callback jitter
            // within a continuous stream should not produce gaps.
            if (_enableSilenceGapFill && chunk.QpcTimestamp > _startQpcTicks)
            {
                double elapsedSec = (chunk.QpcTimestamp - _startQpcTicks) / (double)Stopwatch.Frequency;
                long expectedEndSamples = (long)(elapsedSec * _sampleRate);
                long expectedStartSamples = expectedEndSamples - incomingSamples;
                long missingSamples = expectedStartSamples - _totalSamplesWritten;

                long thresholdSamples = (long)_sampleRate * SilenceGapFillThresholdMs / 1000;
                bool discontinuity = previousSourceEnd != chunk.SampleOffset;
                if (missingSamples > (discontinuity ? 0 : thresholdSamples))
                {
                    long remainingBytes = missingSamples * BytesPerSample;

                    while (remainingBytes > 0)
                    {
                        int slice = (int)Math.Min(remainingBytes, silenceScratch.Length);
                        await fs.WriteAsync(silenceScratch.AsMemory(0, slice)).ConfigureAwait(false);
                        remainingBytes -= slice;
                    }

                    Interlocked.Add(ref _totalSamplesWritten, missingSamples);
                    TotalDriftCorrectionMs += missingSamples * 1000.0 / _sampleRate;
                }
            }

            previousSourceEnd = chunk.SampleOffset + incomingSamples;
            await fs.WriteAsync(chunk.Pcm16kMonoBytes.AsMemory(0, incomingSamples * BytesPerSample)).ConfigureAwait(false);
            Interlocked.Add(ref _totalSamplesWritten, incomingSamples);

            chunksSinceFlush++;
            if (chunksSinceFlush >= 20)
            {
                await fs.FlushAsync().ConfigureAwait(false);
                chunksSinceFlush = 0;
            }
        }

        await fs.FlushAsync().ConfigureAwait(false);
    }

    public async Task<RecordedTrackMetadata> CompleteAsync()
    {
        if (!_completed)
        {
            _completed = true;
            _channel.Writer.TryComplete();
            await _writerTask.ConfigureAwait(false);
        }

        return new RecordedTrackMetadata(
            _channelKind,
            _pcmPath,
            _metaPath,
            EncodedM4aPath: null,
            _sampleRate,
            Channels: 1,
            BitsPerSample: 16,
            _startQpcTicks,
            TotalSamplesWritten);
    }

    public static IReadOnlyList<RecordedTrackMetadata> RecoverTracks(string sessionDirectory)
    {
        var tracks = new List<RecordedTrackMetadata>();
        if (!Directory.Exists(sessionDirectory))
            return tracks;

        foreach (var (channel, name) in new[]
        {
            (AudioChannelKind.RemoteLoopback, "remote"),
            (AudioChannelKind.LocalMic, "local"),
            (AudioChannelKind.Single, "single")
        })
        {
            string metaPath = Path.Combine(sessionDirectory, name + ".meta.json");
            string pcmPath = Path.Combine(sessionDirectory, name + ".pcm");
            if (!File.Exists(metaPath) || !File.Exists(pcmPath))
                continue;
            PcmTrackMeta? meta;
            try
            {
                meta = JsonSerializer.Deserialize<PcmTrackMeta>(File.ReadAllText(metaPath));
            }
            catch (JsonException)
            {
                continue;
            }
            if (meta is not { SampleRate: > 0, Channels: 1, BitsPerSample: 16 } || meta.Channel != channel)
                continue;
            long sampleCount = new FileInfo(pcmPath).Length / BytesPerSample;
            if (sampleCount > 0)
                tracks.Add(new RecordedTrackMetadata(channel, pcmPath, metaPath, null, meta.SampleRate,
                    meta.Channels, meta.BitsPerSample, meta.StartQpcTicks, sampleCount));
        }
        return tracks;
    }

    /// <summary>
    /// Wraps a raw crash-safe .pcm + .meta.json pair into a standard RIFF WAV file
    /// (works even after an unexpected crash or power loss).
    /// </summary>
    public static void WrapPcmToWav(string pcmPath, string metaPath, string outputWavPath)
    {
        var meta = JsonSerializer.Deserialize<PcmTrackMeta>(File.ReadAllText(metaPath))
            ?? throw new InvalidDataException(AppText.Format("Message010", (metaPath)));

        var format = new WaveFormat(meta.SampleRate, meta.BitsPerSample, meta.Channels);
        using var input = File.OpenRead(pcmPath);
        using var writer = new WaveFileWriter(outputWavPath, format);

        var buffer = new byte[64 * 1024];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            writer.Write(buffer, 0, read);
    }

    public async ValueTask DisposeAsync()
    {
        await CompleteAsync().ConfigureAwait(false);
    }
}
