using System.Security.Cryptography;
using System.Text;
using MeetingAssistant.Core.Config;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SherpaOnnx;

namespace MeetingAssistant.Core.Providers;

/// <summary>
/// Encrypts local voice profile names, embeddings, and metadata using Windows DPAPI (CurrentUser scope).
/// </summary>
public sealed class DpapiVoiceProfileProtector : IVoiceProfileProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MeetingAssistant.VoiceProfiles.v1");

    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, optionalEntropy: Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] ciphertext) =>
        ProtectedData.Unprotect(ciphertext, optionalEntropy: Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>
/// Sherpa-ONNX speaker embedding extractor backed by the SHA-256 verified 3D-Speaker ERes2Net model.
/// Reports IsSupported = false whenever the embedding model is missing or unverified.
/// </summary>
public sealed class SherpaOnnxVoiceEmbeddingExtractor : IVoiceEmbeddingExtractor
{
    private readonly AppSettings _settings;
    private readonly LocalModelManager _models;

    public SherpaOnnxVoiceEmbeddingExtractor(AppSettings settings, LocalModelManager models)
    {
        _settings = settings;
        _models = models;
    }

    public string ModelVersion => LocalModelManager.EmbeddingModel.Id;

    public bool IsSupported => _models.AreDiarizationModelsInstalled;

    public async Task<float[]?> ExtractEmbeddingAsync(float[] mono16kSamples, CancellationToken ct = default)
    {
        if (!_settings.EnableLocalVoiceProfiles || !IsSupported || mono16kSamples.Length == 0)
            return null;

        var (_, embPath) = await _models.RequireDiarizationReadyAsync(ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var cfg = new SpeakerEmbeddingExtractorConfig
            {
                Model = embPath,
                NumThreads = Math.Clamp(_settings.LocalThreads, 1, 4),
                Provider = "cpu",
                Debug = 0
            };
            using var extractor = new SpeakerEmbeddingExtractor(cfg);
            using var stream = extractor.CreateStream();
            stream.AcceptWaveform(16000, mono16kSamples);
            stream.InputFinished();
            if (!extractor.IsReady(stream))
                return null;
            return extractor.Compute(stream);
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Reads local recorded or imported audio into 16 kHz mono float samples for on-device voice profile slicing.
/// Never opens capture devices or writes duplicate reference audio files to disk.
/// </summary>
public static class AudioSliceReader
{
    public const int TargetSampleRate = 16_000;

    public static float[] ReadMono16kFloatSamples(string localAudioPath)
    {
        if (string.IsNullOrWhiteSpace(localAudioPath) || !File.Exists(localAudioPath))
            return Array.Empty<float>();

        var ext = Path.GetExtension(localAudioPath).ToLowerInvariant();
        if (ext == ".pcm")
        {
            var bytes = File.ReadAllBytes(localAudioPath);
            int count = bytes.Length / 2;
            var pcmSamples = new float[count];
            for (int i = 0; i < count; i++)
                pcmSamples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
            return pcmSamples;
        }

        using WaveStream reader = ext == ".wav"
            ? new WaveFileReader(localAudioPath)
            : new MediaFoundationReader(localAudioPath);

        ISampleProvider provider = reader.ToSampleProvider();
        if (provider.WaveFormat.Channels > 1)
            provider = new StereoToMonoSampleProvider(provider);
        if (provider.WaveFormat.SampleRate != TargetSampleRate)
            provider = new WdlResamplingSampleProvider(provider, TargetSampleRate);

        var output = new List<float>(TargetSampleRate * 30);
        var buf = new float[TargetSampleRate];
        int read;
        while ((read = provider.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
                output.Add(buf[i]);
        }
        return output.ToArray();
    }

    public static float[] ExtractSlice(float[] mono16kSamples, long startMs, long endMs)
    {
        if (mono16kSamples.Length == 0 || endMs <= startMs)
            return Array.Empty<float>();

        int startIdx = (int)Math.Clamp(startMs * TargetSampleRate / 1000L, 0, mono16kSamples.Length);
        int endIdx = (int)Math.Clamp(endMs * TargetSampleRate / 1000L, startIdx, mono16kSamples.Length);
        int len = endIdx - startIdx;
        if (len <= 0)
            return Array.Empty<float>();

        var slice = new float[len];
        Array.Copy(mono16kSamples, startIdx, slice, 0, len);
        return slice;
    }
}
