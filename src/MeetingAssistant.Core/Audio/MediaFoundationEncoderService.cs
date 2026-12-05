using MeetingAssistant.Core.Config;
using System.Runtime.InteropServices;
using NAudio.Dsp;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MeetingAssistant.Core.Audio;

/// <summary>
/// Pure C# audio encoder built on NAudio + Windows Media Foundation (no external ffmpeg required for core formats).
/// Default mode keeps raw audio (no aggressive denoising); optional 80Hz HPF is gated behind AppSettings.
/// Encodes mono AAC/M4A at 64 kbps (~29 MB/hour).
/// </summary>
public sealed class MediaFoundationEncoderService
{
    private static readonly object InitLock = new();
    private static bool _mfInitialized;

    private readonly AppSettings _settings;

    public MediaFoundationEncoderService(AppSettings settings)
    {
        _settings = settings;
        EnsureMediaFoundationStarted();
    }

    private static void EnsureMediaFoundationStarted()
    {
        lock (InitLock)
        {
            if (!_mfInitialized)
            {
                MediaFoundationApi.Startup();
                _mfInitialized = true;
            }
        }
    }

    /// <summary>
    /// Encodes a raw 16kHz 16-bit mono .pcm file directly into 64 kbps mono M4A (~29 MB/hour).
    /// </summary>
    public string EncodePcmToAacM4a(string pcmPath, string outputM4aPath, int sampleRate = 16000)
    {
        var dir = Path.GetDirectoryName(outputM4aPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sourceFormat = new WaveFormat(sampleRate, 16, 1);
        using var fs = File.OpenRead(pcmPath);
        using var raw = new RawSourceWaveStream(fs, sourceFormat);

        IWaveProvider waveProvider = raw;
        if (_settings.EnableOptionalHighPassFilter)
        {
            var sampleProvider = raw.ToSampleProvider();
            var hpf = new HighPassFilterSampleProvider(sampleProvider, _settings.HighPassCutoffHz);
            waveProvider = new SampleToWaveProvider16(hpf);
        }

        // Windows Media Foundation AAC encoder typically prefers >= 44.1kHz or 48kHz or 16kHz depending on codec;
        // fallback cleanly to 44.1kHz mono if 16kHz AAC profile is rejected by the OS MFT.
        try
        {
            WriteAac(waveProvider, outputM4aPath);
        }
        catch (Exception ex) when (sampleRate != 44100 && ex is ArgumentException or InvalidOperationException or COMException)
        {
            fs.Position = 0;
            using var rawFallback = new RawSourceWaveStream(fs, sourceFormat);
            ISampleProvider sp = rawFallback.ToSampleProvider();
            if (_settings.EnableOptionalHighPassFilter)
                sp = new HighPassFilterSampleProvider(sp, _settings.HighPassCutoffHz);
            var resampled = new WdlResamplingSampleProvider(sp, 44100);
            var pcm16 = new SampleToWaveProvider16(resampled);
            WriteAac(pcm16, outputM4aPath);
        }

        return outputM4aPath;
    }

    /// <summary>
    /// Imports any Windows Media Foundation supported audio/video file (.mp3, .wav, .m4a, .mp4)
    /// into a normalized 64 kbps mono M4A file without needing ffmpeg.
    /// </summary>
    public TimeSpan NormalizeImportedMediaToM4a(string inputPath, string outputM4aPath)
    {
        var ext = Path.GetExtension(inputPath).ToLowerInvariant();
        if (ext is not (".wav" or ".mp3" or ".m4a" or ".mp4"))
        {
            throw new NotSupportedException(
                AppText.Format("Message011", (ext)));
        }

        if (File.Exists(outputM4aPath)) throw new IOException(AppText.Get("Recording.InvalidAudio"));
        ValidateMedia(inputPath);
        using var reader = new MediaFoundationReader(inputPath);
        var duration = reader.TotalTime;
        if (duration <= TimeSpan.Zero)
            throw new InvalidDataException(AppText.Get("Message012"));
        if (duration > _settings.GetMeetingDurationLimit())
            throw new InvalidDataException(AppText.Format("Message013", (_settings.GetMeetingDurationLimit().TotalMinutes)));
        ISampleProvider sp = reader.ToSampleProvider();
        if (sp.WaveFormat.Channels > 1)
            sp = new StereoToMonoSampleProvider(sp) { LeftVolume = 0.5f, RightVolume = 0.5f };

        if (_settings.EnableOptionalHighPassFilter)
            sp = new HighPassFilterSampleProvider(sp, _settings.HighPassCutoffHz);

        if (sp.WaveFormat.SampleRate != 44100)
            sp = new WdlResamplingSampleProvider(sp, 44100);

        var pcm16 = new SampleToWaveProvider16(sp);
        WriteAac(pcm16, outputM4aPath);
        return duration;
    }

    /// <summary>
    /// Mixes two time-aligned 16kHz mono .pcm tracks (remote + local) into a single playback M4A.
    /// </summary>
    public string MixDualPcmForPlayback(string remotePcmPath, string localPcmPath, string outputPlaybackM4aPath)
    {
        var format = new WaveFormat(16000, 16, 1);
        using var fsRemote = File.OpenRead(remotePcmPath);
        using var fsLocal = File.OpenRead(localPcmPath);
        using var rawR = new RawSourceWaveStream(fsRemote, format);
        using var rawL = new RawSourceWaveStream(fsLocal, format);

        var mixer = new MixingSampleProvider(new[]
        {
            new VolumeSampleProvider(rawR.ToSampleProvider()) { Volume = 0.5f },
            new VolumeSampleProvider(rawL.ToSampleProvider()) { Volume = 0.5f }
        });
        var resampled = new WdlResamplingSampleProvider(mixer, 44100);
        var pcm16 = new SampleToWaveProvider16(resampled);
        WriteAac(pcm16, outputPlaybackM4aPath);
        return outputPlaybackM4aPath;
    }

    public void ValidateMedia(string path)
    {
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            AudioIntegrity.ValidateWave(path);
        using var reader = new MediaFoundationReader(path);
        if (reader.TotalTime <= TimeSpan.Zero) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
        var buffer = new byte[64 * 1024];
        long bytes = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) bytes += read;
        if (bytes == 0) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
    }

    private void WriteAac(IWaveProvider source, string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Guid.NewGuid():N}.m4a");
        try
        {
            MediaFoundationEncoder.EncodeToAac(source, temporaryPath, _settings.AacBitrateBps);
            ValidateMedia(temporaryPath);
            File.Move(temporaryPath, path, overwrite: false);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private sealed class HighPassFilterSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly BiQuadFilter _filter;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public HighPassFilterSampleProvider(ISampleProvider source, float cutoffHz)
        {
            _source = source;
            _filter = BiQuadFilter.HighPassFilter(source.WaveFormat.SampleRate, cutoffHz, 0.707f);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            for (int i = 0; i < read; i++)
                buffer[offset + i] = _filter.Transform(buffer[offset + i]);
            return read;
        }
    }
}
