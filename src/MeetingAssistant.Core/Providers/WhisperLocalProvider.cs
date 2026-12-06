using MeetingAssistant.Core.Config;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;
using Whisper.net.LibraryLoader;
using MeetingAssistant.Core.Audio;

namespace MeetingAssistant.Core.Providers;

/// <summary>One reusable native model and one active inference; no external inference client.</summary>
public sealed class WhisperLocalProvider : IAsyncSttProvider, IDisposable
{
    private readonly AppSettings settings;
    private readonly LocalModelManager models;
    private readonly Func<string, string, Action<string>, (WhisperFactory Factory, bool Gpu)> _runtimeLoader;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;
    private string? _modelPath;
    private string? _requestedRuntime;
    private bool _gpu;
    private bool _disposed;

    public WhisperLocalProvider(AppSettings settings, LocalModelManager models)
        : this(settings, models, LocalRuntime.Load) { }

    internal WhisperLocalProvider(
        AppSettings settings,
        LocalModelManager models,
        Func<string, string, Action<string>, (WhisperFactory Factory, bool Gpu)> runtimeLoader)
    {
        this.settings = settings;
        this.models = models;
        _runtimeLoader = runtimeLoader;
    }

    public string ProviderName => "whisper_local";
    public string ActualRuntime { get; private set; } = "";
    public event EventHandler<string>? StageChanged;

    public async Task<AsyncSttTranscriptResult> TranscribeAsync(string localAudioPath, AsyncSttOptions options,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            void Stage(string message) { options.StageProgress?.Report(message); StageChanged?.Invoke(this, message); }
            if (options.Language is not ("auto" or "tr" or "en")) throw new ArgumentException(AppText.Get("Local.Language"));
            Stage(AppText.Get("Message043"));
            // Decoding/resampling and inference run away from the UI thread.
            return await Task.Run(async () =>
            {
                var samples = ReadAudio(localAudioPath, settings.GetMeetingDurationLimit(), ct);
                if (samples.All(s => Math.Abs(s) < 0.0001f)) return new AsyncSttTranscriptResult("local", Array.Empty<AsyncSttToken>());
                Stage(AppText.Get("Local.Loading"));
                string path = await models.RequireReadyAsync(models.Selected, ct).ConfigureAwait(false);
                if (_factory is null || path != _modelPath || _requestedRuntime != settings.LocalRuntime)
                {
                    _factory?.Dispose(); _factory = null; _modelPath = null;
                    try { (_factory, _gpu) = _runtimeLoader(path, settings.LocalRuntime, Stage); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { throw new InvalidOperationException(AppText.Get("Local.RuntimeFailure"), ex); }
                    _modelPath = path;
                    _requestedRuntime = settings.LocalRuntime;
                }
                ActualRuntime = _gpu ? AppText.Get("Local.Gpu") : settings.LocalRuntime == "gpu" ? AppText.Get("Local.CpuFallback") : AppText.Get("Local.Cpu");
                Stage(ActualRuntime);
                var builder = _factory.CreateBuilder().WithThreads(Math.Clamp(settings.LocalThreads, 1, 4))
                    .WithNoSpeechThreshold(0.6f).WithProgressHandler(p => progress?.Report(p));
                var terms = string.Join(", ", options.Glossary?.Terms.Take(64) ?? []);
                if (terms.Length > 0) builder.WithPrompt(terms[..Math.Min(terms.Length, 1024)]);
                if (options.Language == "auto") builder.WithLanguageDetection(); else builder.WithLanguage(options.Language);
                await using var processor = builder.Build();
                Stage(AppText.Format("Local.RuntimeUsed", ActualRuntime));
                var tokens = new List<AsyncSttToken>();
                long totalAudioMs = samples.LongLength * 1000 / 16000;

                // In automatic language mode, whisper.cpp locks onto the first detected language across silence
                // boundaries. Segmenting on >=400ms silence pauses lets each speech region detect its own language
                // while preserving exact continuous timestamps and zero extra overhead for explicit tr/en modes.
                var regions = options.Language == "auto"
                    ? SplitSpeechRegions(samples, 16000)
                    : new List<(int StartSample, int Length)> { (0, samples.Length) };

                if (regions.Count == 0)
                {
                    Stage(AppText.Get("Local.ManualSpeakers"));
                    return new AsyncSttTranscriptResult("local", Array.Empty<AsyncSttToken>());
                }

                for (int r = 0; r < regions.Count; r++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (startSample, length) = regions[r];
                    long offsetMs = startSample * 1000L / 16000;
                    var slice = (startSample == 0 && length == samples.Length)
                        ? samples
                        : samples.AsSpan(startSample, length).ToArray();

                    await foreach (var segment in processor.ProcessAsync(slice, ct).ConfigureAwait(false))
                    {
                        if (string.IsNullOrWhiteSpace(segment.Text)) continue;
                        long start = Math.Max(0, offsetMs + (long)segment.Start.TotalMilliseconds);
                        long end = Math.Min(totalAudioMs, offsetMs + (long)segment.End.TotalMilliseconds);
                        if (end <= start) continue;
                        var language = string.IsNullOrWhiteSpace(segment.Language)
                            ? (options.Language == "auto" ? null : options.Language)
                            : segment.Language;
                        tokens.Add(new AsyncSttToken(segment.Text, start, end, null, language, segment.Probability));
                    }
                    progress?.Report((r + 1) * 100 / regions.Count);
                }

                Stage(AppText.Get("Local.ManualSpeakers"));
                return new AsyncSttTranscriptResult("local", tokens);
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Splits 16kHz mono float audio into speech regions separated by >= 400ms of silence (RMS &lt; 0.005),
    /// with 150ms edge padding and a 28s maximum region cap for Whisper's 30s context window.
    /// </summary>
    internal static List<(int StartSample, int Length)> SplitSpeechRegions(float[] samples, int sampleRate = 16000)
    {
        var regions = new List<(int StartSample, int Length)>();
        if (samples.Length == 0) return regions;

        int frameLen = sampleRate / 50; // 20ms (320 samples at 16kHz)
        int minSilenceFrames = 20;      // 400ms
        int padSamples = sampleRate * 150 / 1000; // 150ms
        int maxRegionSamples = sampleRate * 28;   // 28s
        const float speechRmsThreshold = 0.005f;

        int frameCount = (samples.Length + frameLen - 1) / frameLen;
        bool inSpeech = false;
        int regionStartFrame = 0;
        int lastSpeechFrame = 0;
        int silenceRun = 0;

        for (int f = 0; f < frameCount; f++)
        {
            int offset = f * frameLen;
            int count = Math.Min(frameLen, samples.Length - offset);
            double sumSq = 0;
            for (int i = 0; i < count; i++)
            {
                float s = samples[offset + i];
                sumSq += s * s;
            }
            float rms = (float)Math.Sqrt(sumSq / count);
            bool isSpeech = rms >= speechRmsThreshold;

            if (isSpeech)
            {
                if (!inSpeech)
                {
                    inSpeech = true;
                    regionStartFrame = f;
                }
                lastSpeechFrame = f;
                silenceRun = 0;
            }
            else if (inSpeech)
            {
                silenceRun++;
                if (silenceRun >= minSilenceFrames)
                {
                    AddBoundedRegions(regions, regionStartFrame * frameLen, (lastSpeechFrame + 1) * frameLen, padSamples, maxRegionSamples, samples.Length);
                    inSpeech = false;
                    silenceRun = 0;
                }
            }
        }

        if (inSpeech)
            AddBoundedRegions(regions, regionStartFrame * frameLen, (lastSpeechFrame + 1) * frameLen, padSamples, maxRegionSamples, samples.Length);

        return regions;
    }

    private static void AddBoundedRegions(List<(int StartSample, int Length)> regions, int rawStart, int rawEnd, int pad, int maxLen, int totalLen)
    {
        int start = Math.Max(0, rawStart - pad);
        int end = Math.Min(totalLen, rawEnd + pad);
        while (end - start > maxLen)
        {
            regions.Add((start, maxLen));
            start += maxLen;
        }
        if (end > start)
            regions.Add((start, end - start));
    }

    internal static float[] ReadAudio(string path, TimeSpan limit, CancellationToken ct)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(AppText.Format("Message044", Path.GetFileName(path)), path);
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)) AudioIntegrity.ValidateWave(path);
        if (Path.GetExtension(path).Equals(".pcm", StringComparison.OrdinalIgnoreCase) && new FileInfo(path).Length % 2 != 0)
            throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
        using FileStream? pcmStream = Path.GetExtension(path).Equals(".pcm", StringComparison.OrdinalIgnoreCase)
            ? File.OpenRead(path) : null;
        using WaveStream reader = pcmStream is not null
            ? new RawSourceWaveStream(pcmStream, new WaveFormat(16000, 16, 1))
            : Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(path) : new MediaFoundationReader(path);
        if (reader.Length == 0 || reader.TotalTime <= TimeSpan.Zero || reader.TotalTime > limit)
            throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
        ISampleProvider source = reader.ToSampleProvider();
        if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
        if (source.WaveFormat.Channels != 1) throw new NotSupportedException(AppText.Get("Recording.Unsupported"));
        if (source.WaveFormat.SampleRate != 16000) source = new WdlResamplingSampleProvider(source, 16000);
        int initialCapacity = (int)Math.Clamp(Math.Ceiling(reader.TotalTime.TotalSeconds * 16000) + 16000, 16000, limit.TotalSeconds * 16000 + 16000);
        var samples = new List<float>(initialCapacity); var buffer = new float[16000]; int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (samples.Count + read > limit.TotalSeconds * 16000) throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
            for (int i = 0; i < read; i++)
            {
                if (!float.IsFinite(buffer[i])) throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
                samples.Add(Math.Clamp(buffer[i], -1, 1));
            }
        }
        if (samples.Count == 0) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
        return samples.ToArray();
    }
    public void Dispose()
    {
        _gate.Wait();
        try { if (_disposed) return; _disposed = true; _factory?.Dispose(); _factory = null; }
        finally { _gate.Release(); }
    }
}
