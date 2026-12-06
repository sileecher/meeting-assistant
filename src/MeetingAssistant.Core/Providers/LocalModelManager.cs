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

/// <summary>Only explicit DownloadAsync calls access the network; inference has no HTTP dependency.</summary>
public sealed class LocalModelManager
{
    private readonly AppSettings settings;
    private readonly HttpClient http;
    private readonly IReadOnlyList<LocalModel> _catalog;
    private readonly Func<string, long> _freeSpace;
    public LocalModelManager(AppSettings settings, HttpClient http) : this(settings, http, Catalog,
        path => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace) { }
    internal LocalModelManager(AppSettings settings, HttpClient http, IReadOnlyList<LocalModel> catalog, Func<string, long> freeSpace)
    { this.settings = settings; this.http = http; _catalog = catalog; _freeSpace = freeSpace; }
    public static IReadOnlyList<LocalModel> Catalog { get; } = new[]
    {
        new LocalModel("base",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        new LocalModel("small",487601967,"1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        new LocalModel("medium",1533763059,"6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208")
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
}
