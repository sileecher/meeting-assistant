using System.Net;
using System.Security.Cryptography;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class LocalDiarizationTests : IDisposable
{
    private readonly string _tempDir;

    public LocalDiarizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MeetingAssistant_DiarTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task LocalModelManager_DiarizationDownloadVerifyAndDelete_WorksEndToEnd()
    {
        var segBytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var embBytes = new byte[] { 9, 10, 11, 12, 13, 14, 15, 16, 17, 18 };
        var segSha = Convert.ToHexString(SHA256.HashData(segBytes)).ToLowerInvariant();
        var embSha = Convert.ToHexString(SHA256.HashData(embBytes)).ToLowerInvariant();

        var catalog = new[]
        {
            new DiarizationModel("seg-test", "seg.onnx", segBytes.Length, segSha, "https://example.invalid/seg.onnx", "MIT", "segmentation"),
            new DiarizationModel("emb-test", "emb.onnx", embBytes.Length, embSha, "https://example.invalid/emb.onnx", "Apache-2.0", "embedding")
        };

        int httpCalls = 0;
        using var http = new HttpClient(new StubHandler(req =>
        {
            httpCalls++;
            var data = req.RequestUri!.AbsolutePath.EndsWith("seg.onnx") ? segBytes : embBytes;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }));

        var settings = new AppSettings { DataDirectory = _tempDir };
        var mgr = new LocalModelManager(settings, http, LocalModelManager.Catalog, catalog, _ => 1024L * 1024 * 1024);

        Assert.False(mgr.AreDiarizationModelsInstalled);
        await Assert.ThrowsAsync<FileNotFoundException>(() => mgr.RequireDiarizationReadyAsync());
        Assert.Equal(0, httpCalls); // Readiness check never hits network

        var progressValues = new List<int>();
        await mgr.DownloadDiarizationModelsAsync(new Progress<int>(p => progressValues.Add(p)));
        Assert.Equal(2, httpCalls);
        Assert.True(mgr.AreDiarizationModelsInstalled);
        Assert.Equal(segBytes.Length + embBytes.Length, mgr.DiarizationInstalledBytes);

        var (segPath, embPath) = await mgr.RequireDiarizationReadyAsync();
        Assert.True(File.Exists(segPath));
        Assert.True(File.Exists(embPath));

        // Corrupting a file fails verification
        await File.WriteAllBytesAsync(segPath, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 });
        await Assert.ThrowsAsync<InvalidDataException>(() => mgr.RequireDiarizationReadyAsync());

        // Confirmed delete removes both files
        await mgr.DeleteDiarizationModelsAsync(confirmed: false);
        Assert.True(File.Exists(segPath));
        await mgr.DeleteDiarizationModelsAsync(confirmed: true);
        Assert.False(File.Exists(segPath));
        Assert.False(File.Exists(embPath));
        Assert.False(mgr.AreDiarizationModelsInstalled);
    }

    [Fact]
    public async Task SherpaOnnxDiarizer_FallsBackGracefullyWhenModelsMissing_AndMakesZeroHttpCalls()
    {
        int httpCalls = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            httpCalls++;
            throw new InvalidOperationException("Network must not be called during diarization");
        }));

        var settings = new AppSettings { DataDirectory = _tempDir };
        var mgr = new LocalModelManager(settings, http);
        var diarizer = new SherpaOnnxDiarizer(settings, mgr, NullLogger<SherpaOnnxDiarizer>.Instance);

        var wavPath = Path.Combine(_tempDir, "dummy.pcm");
        await File.WriteAllBytesAsync(wavPath, new byte[3200]);

        var result = await diarizer.DiarizeAsync(wavPath, new DiarizationOptions());
        Assert.False(result.Succeeded);
        Assert.Empty(result.Segments);
        Assert.False(string.IsNullOrWhiteSpace(result.FallbackReason));
        Assert.Equal(0, httpCalls);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
