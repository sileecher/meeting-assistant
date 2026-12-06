using MeetingAssistant.Core.Config;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using SherpaOnnx;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Local CPU speaker diarizer backed by Sherpa-ONNX OfflineSpeakerDiarization
/// (pyannote-segmentation-3.0 + 3D-Speaker ERes2Net embeddings).
/// </summary>
public sealed class SherpaOnnxDiarizer : ISpeakerDiarizer
{
    public const int RequiredSampleRate = 16000;
    private readonly AppSettings _settings;
    private readonly LocalModelManager _models;
    private readonly ILogger<SherpaOnnxDiarizer>? _logger;

    public SherpaOnnxDiarizer(AppSettings settings, LocalModelManager models, ILogger<SherpaOnnxDiarizer>? logger = null)
    {
        _settings = settings;
        _models = models;
        _logger = logger;
    }

    public async Task<DiarizationResult> DiarizeAsync(
        string audioPath,
        DiarizationOptions options,
        IProgress<string>? stageProgress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
            return new DiarizationResult([], 0, false, AppText.Get("Local.DiarizationFallbackMissingAudio"));

        string segPath;
        string embPath;
        try
        {
            (segPath, embPath) = await _models.RequireDiarizationReadyAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogInformation(ex, "Local diarization models are not ready; falling back to unknown speakers.");
            return new DiarizationResult([], 0, false, ex.Message);
        }

        stageProgress?.Report(AppText.Get("Local.Diarizing"));

        try
        {
            return await Task.Run(() => RunDiarizationCpu(audioPath, segPath, embPath, options, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Local diarization failed for {AudioPath}; falling back to unknown speakers.", audioPath);
            return new DiarizationResult([], 0, false, ex.Message);
        }
    }

    private DiarizationResult RunDiarizationCpu(
        string audioPath,
        string segPath,
        string embPath,
        DiarizationOptions options,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var samples = LoadMono16kFloatSamples(audioPath, ct);
        if (samples.Length == 0)
            return new DiarizationResult([], 0, true);

        int threads = Math.Clamp(options.MaxThreads ?? _settings.LocalThreads, 1, 4);
        int numClusters = options.ExpectedSpeakerCount is >= 2 ? options.ExpectedSpeakerCount.Value : -1;
        float threshold = Math.Clamp(options.ClusterThreshold, 0.10f, 1.50f);

        var config = new OfflineSpeakerDiarizationConfig();
        config.Segmentation.Pyannote.Model = segPath;
        config.Segmentation.NumThreads = threads;
        config.Segmentation.Provider = "cpu";
        config.Embedding.Model = embPath;
        config.Embedding.NumThreads = threads;
        config.Embedding.Provider = "cpu";
        config.Clustering.NumClusters = numClusters;
        config.Clustering.Threshold = threshold;
        config.MinDurationOn = 0.2f;
        config.MinDurationOff = 0.5f;

        using var diarizer = new OfflineSpeakerDiarization(config);
        ct.ThrowIfCancellationRequested();

        OfflineSpeakerDiarizationProgressCallback cb = (int processed, int total, IntPtr _) =>
            ct.IsCancellationRequested ? 1 : 0;

        var rawSegments = diarizer.ProcessWithCallback(samples, cb, IntPtr.Zero);
        ct.ThrowIfCancellationRequested();

        var results = new List<DiarizationSegment>(rawSegments.Length);
        var distinctSpeakers = new HashSet<int>();
        foreach (var seg in rawSegments)
        {
            long startMs = Math.Max(0, (long)Math.Round(seg.Start * 1000.0));
            long endMs = Math.Max(startMs, (long)Math.Round(seg.End * 1000.0));
            if (endMs <= startMs)
                continue;
            results.Add(new DiarizationSegment(startMs, endMs, seg.Speaker));
            distinctSpeakers.Add(seg.Speaker);
        }

        results.Sort((a, b) =>
        {
            int cmp = a.StartMs.CompareTo(b.StartMs);
            return cmp != 0 ? cmp : a.EndMs.CompareTo(b.EndMs);
        });

        return new DiarizationResult(results, distinctSpeakers.Count, true);
    }

    private static float[] LoadMono16kFloatSamples(string audioPath, CancellationToken ct)
    {
        if (audioPath.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = File.ReadAllBytes(audioPath);
            ct.ThrowIfCancellationRequested();
            int count = bytes.Length / 2;
            var samples = new float[count];
            for (int i = 0; i < count; i++)
                samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
            return samples;
        }

        using var reader = new MediaFoundationReader(audioPath);
        var targetFormat = new WaveFormat(RequiredSampleRate, 16, 1);
        using var resampler = new MediaFoundationResampler(reader, targetFormat) { ResamplerQuality = 30 };
        var buffer = new byte[16384];
        int initialCapacity = (int)Math.Clamp(Math.Ceiling(reader.TotalTime.TotalSeconds * RequiredSampleRate) + RequiredSampleRate, RequiredSampleRate * 16, 120_000_000);
        var list = new List<float>(initialCapacity);
        int read;
        while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            int sampleCount = read / 2;
            for (int i = 0; i < sampleCount; i++)
                list.Add(BitConverter.ToInt16(buffer, i * 2) / 32768f);
        }
        return list.ToArray();
    }
}
