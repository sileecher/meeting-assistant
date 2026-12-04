using MeetingAssistant.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MeetingAssistant.Core.Audio;

public sealed record SpeechActivityHint(long StartMs, long EndMs, float MeanProbability);

public sealed record VadGateDecision(
    bool ShouldSendAudio,
    bool SpeechJustEnded,
    IReadOnlyList<byte[]> FramesToEmit);

/// <summary>
/// Local CPU Silero VAD (ONNX Runtime) wrapper with graceful RMS energy fallback if silero_vad.onnx
/// is not yet bundled in Assets/. Used ONLY as:
/// 1) Low-threshold live mic gate (150ms min speech + 300ms pre-roll + 600ms hangover -> keeps "Evet/Tamam"),
/// 2) Non-destructive speech-activity hint metadata for async post-processing (never deletes raw audio!).
/// </summary>
public sealed class SileroVadProcessor : IDisposable
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 512; // 32ms at 16kHz

    private readonly InferenceSession? _session;
    private readonly float[] _state = new float[2 * 1 * 128];
    private readonly ILogger<SileroVadProcessor>? _logger;

    public bool IsOnnxModelLoaded => _session is not null;

    public SileroVadProcessor(AppSettings settings, ILogger<SileroVadProcessor>? logger = null)
        : this(settings.SileroVadModelPath, logger)
    {
    }

    public SileroVadProcessor(string? onnxModelPath, ILogger<SileroVadProcessor>? logger = null)
    {
        _logger = logger;
        if (!string.IsNullOrWhiteSpace(onnxModelPath) && File.Exists(onnxModelPath))
        {
            try
            {
                var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                _session = new InferenceSession(onnxModelPath, opts);
                _logger?.LogInformation("Loaded Silero VAD ONNX model from {Path}", onnxModelPath);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to load Silero VAD ONNX model; falling back to RMS energy VAD.");
                _session = null;
            }
        }
    }

    public float EvaluateFrame(ReadOnlySpan<float> samples512)
    {
        if (samples512.Length != FrameSamples)
            throw new ArgumentException($"Silero VAD requires exactly {FrameSamples} float samples (32ms @ 16kHz).");

        if (_session is null)
            return ComputeEnergyFallbackProbability(samples512);

        var inputArr = samples512.ToArray();
        var inputTensor = new DenseTensor<float>(inputArr, new[] { 1, FrameSamples });
        var srTensor = new DenseTensor<long>(new long[] { SampleRate }, new[] { 1 });
        var stateTensor = new DenseTensor<float>(_state, new[] { 2, 1, 128 });

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", inputTensor),
            NamedOnnxValue.CreateFromTensor("sr", srTensor),
            NamedOnnxValue.CreateFromTensor("state", stateTensor)
        };

        using var results = _session.Run(inputs);
        var list = results.ToList();
        float prob = list[0].AsTensor<float>()[0];

        if (list.Count > 1)
        {
            var nextState = list[1].AsTensor<float>().ToArray();
            Array.Copy(nextState, _state, Math.Min(nextState.Length, _state.Length));
        }

        return prob;
    }

    public float EvaluatePcm16Block(ReadOnlySpan<byte> pcm16Bytes)
    {
        int totalSamples = pcm16Bytes.Length / 2;
        if (totalSamples < FrameSamples)
            return 0f;

        float maxProb = 0f;
        var frame = new float[FrameSamples];
        for (int offset = 0; offset + FrameSamples <= totalSamples; offset += FrameSamples)
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                int byteIdx = (offset + i) * 2;
                short s = (short)(pcm16Bytes[byteIdx] | (pcm16Bytes[byteIdx + 1] << 8));
                frame[i] = s / 32768f;
            }
            float p = EvaluateFrame(frame);
            if (p > maxProb)
                maxProb = p;
        }
        return maxProb;
    }

    public void ResetState() => Array.Clear(_state, 0, _state.Length);

    /// <summary>
    /// Non-destructively analyzes a raw 16kHz PCM file to produce speech activity intervals (metadata hints only).
    /// </summary>
    public IReadOnlyList<SpeechActivityHint> AnalyzePcmFileHints(string pcm16Path, float threshold = 0.50f)
    {
        ResetState();
        var hints = new List<SpeechActivityHint>();
        var frameBytes = new byte[FrameSamples * 2];
        var floatFrame = new float[FrameSamples];

        bool inSpeech = false;
        long speechStartMs = 0;
        double probSum = 0;
        int probCount = 0;
        long frameIdx = 0;

        using var fs = File.OpenRead(pcm16Path);
        while (fs.Read(frameBytes, 0, frameBytes.Length) == frameBytes.Length)
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                short s = (short)(frameBytes[i * 2] | (frameBytes[i * 2 + 1] << 8));
                floatFrame[i] = s / 32768f;
            }

            float p = EvaluateFrame(floatFrame);
            long ms = frameIdx * 32;

            if (p >= threshold)
            {
                if (!inSpeech)
                {
                    inSpeech = true;
                    speechStartMs = ms;
                    probSum = 0;
                    probCount = 0;
                }
                probSum += p;
                probCount++;
            }
            else if (inSpeech)
            {
                inSpeech = false;
                hints.Add(new SpeechActivityHint(speechStartMs, ms, (float)(probSum / Math.Max(1, probCount))));
            }

            frameIdx++;
        }

        if (inSpeech)
            hints.Add(new SpeechActivityHint(speechStartMs, frameIdx * 32, (float)(probSum / Math.Max(1, probCount))));

        return hints;
    }

    private static float ComputeEnergyFallbackProbability(ReadOnlySpan<float> samples)
    {
        double sumSq = 0;
        for (int i = 0; i < samples.Length; i++)
            sumSq += samples[i] * samples[i];
        double rms = Math.Sqrt(sumSq / samples.Length);
        return (float)Math.Clamp(rms * 15.0, 0.0, 1.0);
    }

    public void Dispose() => _session?.Dispose();
}

/// <summary>
/// Stateful real-time microphone gate with pre-roll ring buffer (300ms), low min-speech (150ms)
/// to preserve short words like "Evet"/"Tamam", and hangover (600ms) before triggering finalize.
/// </summary>
public sealed class LiveMicVadGate
{
    private readonly SileroVadProcessor _vad;
    private readonly float _threshold;
    private readonly int _preRollMaxChunks;
    private readonly int _hangoverChunks;
    private readonly Queue<byte[]> _preRoll = new();

    private bool _inSpeech;
    private int _silentChunksInRow;

    public LiveMicVadGate(
        SileroVadProcessor vad,
        float threshold = 0.50f,
        int chunkDurationMs = 100,
        int preRollMs = 300,
        int hangoverMs = 600)
    {
        _vad = vad;
        _threshold = threshold;
        _preRollMaxChunks = Math.Max(1, (int)Math.Ceiling(preRollMs / (double)chunkDurationMs));
        _hangoverChunks = Math.Max(1, (int)Math.Ceiling(hangoverMs / (double)chunkDurationMs));
    }

    public VadGateDecision ProcessChunk(byte[] pcm16kChunk)
    {
        float prob = _vad.EvaluatePcm16Block(pcm16kChunk);
        bool isSpeech = prob >= _threshold;
        var emit = new List<byte[]>();

        if (isSpeech)
        {
            _silentChunksInRow = 0;
            if (!_inSpeech)
            {
                _inSpeech = true;
                while (_preRoll.Count > 0)
                    emit.Add(_preRoll.Dequeue());
            }
            emit.Add(pcm16kChunk);
            return new VadGateDecision(true, SpeechJustEnded: false, emit);
        }

        if (_inSpeech)
        {
            _silentChunksInRow++;
            emit.Add(pcm16kChunk);
            if (_silentChunksInRow >= _hangoverChunks)
            {
                _inSpeech = false;
                _silentChunksInRow = 0;
                return new VadGateDecision(true, SpeechJustEnded: true, emit);
            }
            return new VadGateDecision(true, SpeechJustEnded: false, emit);
        }

        _preRoll.Enqueue(pcm16kChunk);
        while (_preRoll.Count > _preRollMaxChunks)
            _preRoll.Dequeue();

        return new VadGateDecision(false, SpeechJustEnded: false, emit);
    }

    public void Reset()
    {
        _preRoll.Clear();
        _inSpeech = false;
        _silentChunksInRow = 0;
        _vad.ResetState();
    }
}
