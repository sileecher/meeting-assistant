using System.Security.Cryptography;
using System.Text;
using MeetingAssistant.Core.Config;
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
