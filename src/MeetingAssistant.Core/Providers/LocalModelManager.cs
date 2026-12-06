using System.Security.Cryptography;
using MeetingAssistant.Core.Config;

namespace MeetingAssistant.Core.Providers;

public sealed record LocalModel(string Id, long Bytes, string Sha256)
{
    public const string Revision = "5359861c739e955e79d9a303bcbc70fb988958b1";
    public string Url => $"https://huggingface.co/ggerganov/whisper.cpp/resolve/{Revision}/ggml-{Id}.bin";
    public string License => "MIT (OpenAI Whisper / whisper.cpp)";
    public override string ToString() => $"{Id} ({Bytes / 1_000_000} MB)";
}

public sealed record DiarizationModel(
    string Id,
    string FileName,
    long Bytes,
    string Sha256,
    string Url,
    string License,
    string Role,
    int SampleRateHz = 16000)
{
    public override string ToString() => $"{Id} ({Bytes / 1_000_000.0:F1} MB)";
}

/// <summary>Only explicit DownloadAsync calls access the network; inference has no HTTP dependency.</summary>
public sealed class LocalModelManager
{
    private readonly AppSettings settings;
    private readonly HttpClient http;
    private readonly IReadOnlyList<LocalModel> _catalog;
    private readonly IReadOnlyList<DiarizationModel> _diarizationCatalog;
    private readonly Func<string, long> _freeSpace;
    public LocalModelManager(AppSettings settings, HttpClient http) : this(settings, http, Catalog, DiarizationCatalog,
        path => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace) { }
    internal LocalModelManager(AppSettings settings, HttpClient http, IReadOnlyList<LocalModel> catalog, Func<string, long> freeSpace)
        : this(settings, http, catalog, DiarizationCatalog, freeSpace) { }
    internal LocalModelManager(AppSettings settings, HttpClient http, IReadOnlyList<LocalModel> catalog,
        IReadOnlyList<DiarizationModel> diarizationCatalog, Func<string, long> freeSpace)
    { this.settings = settings; this.http = http; _catalog = catalog; _diarizationCatalog = diarizationCatalog; _freeSpace = freeSpace; }
    public static IReadOnlyList<LocalModel> Catalog { get; } = new[]
    {
        new LocalModel("base",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        new LocalModel("small",487601967,"1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        new LocalModel("medium",1533763059,"6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208")
    };
    public static DiarizationModel SegmentationModel { get; } = new(
        "pyannote-segmentation-3-0-int8",
        "pyannote-segmentation-3-0.int8.onnx",
        1540506,
        "d582f4b4c6b48205de7e0643c57df0df5615a3c176189be3fc461e9d18827b5d",
        "https://huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0/resolve/9403a6902bb58e3d5ae8c7e77c3422de279db2e0/model.int8.onnx",
        "MIT (pyannote / CNRS; exported by k2-fsa/sherpa-onnx)",
        "segmentation",
        16000);
    public static DiarizationModel EmbeddingModel { get; } = new(
        "3dspeaker-eres2net-en-voxceleb-16k",
        "3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx",
        26485264,
        "c4947caf150b8502fdd75bbe4089b971ab1ec42e90ee3ba547faca2cde44d9ee",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx",
        "Apache-2.0 (3D-Speaker / ModelScope; exported by k2-fsa/sherpa-onnx)",
        "embedding",
        16000);
    public static IReadOnlyList<DiarizationModel> DiarizationCatalog { get; } = new[]
    {
        SegmentationModel,
        EmbeddingModel
    };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (long Length, DateTime Modified)> _verified = new();
    public LocalModel Selected => _catalog.SingleOrDefault(m => m.Id == settings.LocalModelId)
        ?? throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
    public string PathFor(LocalModel model)
    {
        if (!_catalog.Contains(model) || model.Id != Path.GetFileName(model.Id) || model.Id is "." or "..") throw new ArgumentException(nameof(model));
        return Path.Combine(settings.ModelsDirectory, $"ggml-{model.Id}.bin");
    }
    public bool IsInstalled(LocalModel model) => File.Exists(PathFor(model)) && new FileInfo(PathFor(model)).Length == model.Bytes;
    public long StorageBytes => Directory.Exists(settings.ModelsDirectory)
        ? Directory.EnumerateFiles(settings.ModelsDirectory).Sum(p => new FileInfo(p).Length) : 0;

    public async Task<string> RequireReadyAsync(LocalModel model, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await VerifyAsync(model, ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
    private async Task<string> VerifyAsync(LocalModel model, CancellationToken ct)
    {
        string path = PathFor(model);
        if (!File.Exists(path)) throw new FileNotFoundException(AppText.Get("Local.MissingModel"));
        var file = new FileInfo(path);
        if (file.Length != model.Bytes) throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
        var stamp = (file.Length, file.LastWriteTimeUtc);
        if (_verified.TryGetValue(path, out var prior) && prior == stamp) return path;
        await using var input = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
        if (!hash.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
        _verified[path] = stamp;
        return path;
    }
    public async Task DownloadAsync(LocalModel model, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") == "1")
            throw new InvalidOperationException(AppText.Get("Local.OfflineDownload"));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        string temporary = PathFor(model) + ".download";
        try
        {
            if (IsInstalled(model))
            {
                try { await VerifyAsync(model, ct).ConfigureAwait(false); return; }
                catch (InvalidDataException) { /* Explicit download may replace a corrupt installation. */ }
            }
            Directory.CreateDirectory(settings.ModelsDirectory);
            if (_freeSpace(settings.ModelsDirectory) < model.Bytes + 64L * 1024 * 1024) throw new IOException(AppText.Get("Local.DiskFull"));
            using var response = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size != model.Bytes) throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920]; long total = 0; int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > model.Bytes) throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report((int)(total * 100 / model.Bytes));
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
                if (total != model.Bytes) throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
            }
            await using (var input = File.OpenRead(temporary))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppText.Get("Local.InvalidModel"));
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, PathFor(model), true);
            _verified.Remove(PathFor(model));
        }
        finally { try { File.Delete(temporary); } finally { _gate.Release(); } }
    }
    public async Task DeleteAsync(LocalModel model, bool confirmed, CancellationToken ct = default)
    {
        if (!confirmed) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { File.Delete(PathFor(model)); _verified.Remove(PathFor(model)); }
        finally { _gate.Release(); }
    }

    public string DiarizationPathFor(DiarizationModel model)
    {
        if (!_diarizationCatalog.Contains(model) || model.FileName != Path.GetFileName(model.FileName) || model.FileName is "." or "..")
            throw new ArgumentException(nameof(model));
        return Path.Combine(settings.ModelsDirectory, model.FileName);
    }

    public bool IsInstalled(DiarizationModel model) => File.Exists(DiarizationPathFor(model)) && new FileInfo(DiarizationPathFor(model)).Length == model.Bytes;
    public bool AreDiarizationModelsInstalled => _diarizationCatalog.Count >= 2 && _diarizationCatalog.All(IsInstalled);
    public long DiarizationTotalBytes => _diarizationCatalog.Sum(m => m.Bytes);
    public long DiarizationInstalledBytes => _diarizationCatalog.Where(m => File.Exists(DiarizationPathFor(m))).Sum(m => new FileInfo(DiarizationPathFor(m)).Length);

    public async Task<(string SegmentationPath, string EmbeddingPath)> RequireDiarizationReadyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var seg = _diarizationCatalog.FirstOrDefault(m => m.Role == "segmentation")
                ?? throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));
            var emb = _diarizationCatalog.FirstOrDefault(m => m.Role == "embedding")
                ?? throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));
            var segPath = await VerifyFileAsync(DiarizationPathFor(seg), seg.Bytes, seg.Sha256, "Local.DiarizationMissingModel", "Local.DiarizationInvalidModel", ct).ConfigureAwait(false);
            var embPath = await VerifyFileAsync(DiarizationPathFor(emb), emb.Bytes, emb.Sha256, "Local.DiarizationMissingModel", "Local.DiarizationInvalidModel", ct).ConfigureAwait(false);
            return (segPath, embPath);
        }
        finally { _gate.Release(); }
    }

    public async Task DownloadDiarizationModelsAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") == "1")
            throw new InvalidOperationException(AppText.Get("Local.OfflineDownload"));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long totalExpected = _diarizationCatalog.Sum(m => m.Bytes);
            Directory.CreateDirectory(settings.ModelsDirectory);
            if (_freeSpace(settings.ModelsDirectory) < totalExpected + 64L * 1024 * 1024)
                throw new IOException(AppText.Get("Local.DiskFull"));

            long completedBefore = 0;
            foreach (var model in _diarizationCatalog)
            {
                string target = DiarizationPathFor(model);
                string temporary = target + ".download";
                try
                {
                    if (IsInstalled(model))
                    {
                        try
                        {
                            await VerifyFileAsync(target, model.Bytes, model.Sha256, "Local.DiarizationMissingModel", "Local.DiarizationInvalidModel", ct).ConfigureAwait(false);
                            completedBefore += model.Bytes;
                            progress?.Report((int)(completedBefore * 100 / Math.Max(1, totalExpected)));
                            continue;
                        }
                        catch (InvalidDataException) { /* Explicit download may replace a corrupt installation. */ }
                    }

                    using var response = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength is long size && size != model.Bytes)
                        throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));

                    await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        long fileTotal = 0;
                        int read;
                        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        {
                            fileTotal += read;
                            if (fileTotal > model.Bytes)
                                throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));
                            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            progress?.Report((int)((completedBefore + fileTotal) * 100 / Math.Max(1, totalExpected)));
                        }
                        await output.FlushAsync(ct).ConfigureAwait(false);
                        if (fileTotal != model.Bytes)
                            throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));
                    }

                    await using (var input = File.OpenRead(temporary))
                    {
                        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
                        if (!hash.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(AppText.Get("Local.DiarizationInvalidModel"));
                    }

                    ct.ThrowIfCancellationRequested();
                    File.Move(temporary, target, true);
                    _verified.Remove(target);
                    completedBefore += model.Bytes;
                    progress?.Report((int)(completedBefore * 100 / Math.Max(1, totalExpected)));
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteDiarizationModelsAsync(bool confirmed, CancellationToken ct = default)
    {
        if (!confirmed) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var model in _diarizationCatalog)
            {
                string path = DiarizationPathFor(model);
                if (File.Exists(path)) File.Delete(path);
                _verified.Remove(path);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<string> VerifyFileAsync(string path, long expectedBytes, string expectedSha256, string missingKey, string invalidKey, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(AppText.Get(missingKey));
        var file = new FileInfo(path);
        if (file.Length != expectedBytes) throw new InvalidDataException(AppText.Get(invalidKey));
        var stamp = (file.Length, file.LastWriteTimeUtc);
        if (_verified.TryGetValue(path, out var prior) && prior == stamp) return path;
        await using var input = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
        if (!hash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppText.Get(invalidKey));
        _verified[path] = stamp;
        return path;
    }
}
