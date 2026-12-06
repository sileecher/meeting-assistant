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
                await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(segment.Text)) continue;
                    long start = Math.Max(0, (long)segment.Start.TotalMilliseconds);
                    long end = Math.Min(samples.LongLength * 1000 / 16000, (long)segment.End.TotalMilliseconds);
                    if (end <= start) continue;
                    var language = string.IsNullOrWhiteSpace(segment.Language)
                        ? (options.Language == "auto" ? null : options.Language)
                        : segment.Language;
                    tokens.Add(new AsyncSttToken(segment.Text, start, end, null, language, segment.Probability));
                }
                Stage(AppText.Get("Local.ManualSpeakers"));
                return new AsyncSttTranscriptResult("local", tokens);
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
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
        var samples = new List<float>(); var buffer = new float[16000]; int read;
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
