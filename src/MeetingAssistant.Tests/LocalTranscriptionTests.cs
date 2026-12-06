using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Providers;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class LocalTranscriptionTests : IDisposable
{
    private readonly AppSettings _settings = new() { DataDirectory = Path.Combine(Path.GetTempPath(), "local-" + Guid.NewGuid().ToString("N")), LocalModelId = "base" };
    private static readonly byte[] Weights = [1, 2, 3, 4];
    private readonly LocalModel _model = new("base", Weights.Length, Convert.ToHexString(SHA256.HashData(Weights)));
    private sealed class Network(Func<CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("huggingface.co", request.RequestUri!.Host);
            return response(ct);
        }
    }
    private static HttpResponseMessage Response(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private LocalModelManager Manager(HttpClient http, long space = long.MaxValue) => new(_settings, http, [_model], _ => space);

    [Fact] public async Task MissingModelNeverStartsNetwork()
    {
        using var network = new Network(_ => throw new Exception("forbidden")); using var http = new HttpClient(network);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Manager(http).RequireReadyAsync(_model)); Assert.Equal(0, network.Calls);
    }
    [Fact] public async Task ExplicitDownloadVerifiesAndReusesInstalledModel()
    {
        using var network = new Network(_ => Task.FromResult(Response(Weights))); using var http = new HttpClient(network);
        var models = Manager(http); await models.DownloadAsync(_model);
        Assert.True(models.IsInstalled(_model)); Assert.Equal(models.PathFor(_model), await models.RequireReadyAsync(_model));
        await models.DownloadAsync(_model); Assert.Equal(1, network.Calls); Assert.Equal(4, models.StorageBytes);
    }
    [Fact] public async Task IncompleteDownloadIsNeverReady()
    {
        using var http = new HttpClient(new Network(_ => Task.FromResult(Response([1, 2])))); var models = Manager(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => models.DownloadAsync(_model)); Assert.False(models.IsInstalled(_model));
        Assert.False(File.Exists(models.PathFor(_model) + ".download"));
    }
    [Fact] public async Task SameSizeCorruptDownloadCannotReplaceValidFile()
    {
        using var http = new HttpClient(new Network(_ => Task.FromResult(Response([4, 3, 2, 1])))); var models = Manager(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => models.DownloadAsync(_model)); Assert.False(models.IsInstalled(_model));
    }
    [Fact] public async Task InstalledCorruptionIsRejectedAndCanBeRepairedExplicitly()
    {
        using var http = new HttpClient(new Network(_ => Task.FromResult(Response(Weights)))); var models = Manager(http);
        Directory.CreateDirectory(_settings.ModelsDirectory); await File.WriteAllBytesAsync(models.PathFor(_model), [4, 3, 2, 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => models.RequireReadyAsync(_model));
        await models.DownloadAsync(_model); await models.RequireReadyAsync(_model);
    }
    [Fact] public async Task InsufficientStorageFailsBeforeNetwork()
    {
        using var network = new Network(_ => throw new Exception("forbidden")); using var http = new HttpClient(network);
        await Assert.ThrowsAsync<IOException>(() => Manager(http, 0).DownloadAsync(_model)); Assert.Equal(0, network.Calls);
    }
    [Fact] public async Task CancelledDownloadDoesNotInstallAndReleasesGuard()
    {
        using var entered = new CancellationTokenSource();
        using var network = new Network(async ct => { entered.Cancel(); await Task.Delay(Timeout.Infinite, ct); return Response(Weights); });
        using var http = new HttpClient(network); var models = Manager(http); using var cancel = new CancellationTokenSource();
        var running = models.DownloadAsync(_model, ct: cancel.Token);
        Assert.True(entered.IsCancellationRequested); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(models.IsInstalled(_model)); await models.DeleteAsync(_model, true);
    }
    [Fact] public async Task DeleteRequiresConfirmationAndRejectsUnknownPaths()
    {
        using var http = new HttpClient(new Network(_ => Task.FromResult(Response(Weights)))); var models = Manager(http);
        await models.DownloadAsync(_model); await models.DeleteAsync(_model, false); Assert.True(models.IsInstalled(_model));
        await models.DeleteAsync(_model, true); Assert.False(models.IsInstalled(_model));
        Assert.Throws<ArgumentException>(() => models.PathFor(new("../escape", 4, "hash")));
    }
    [Fact] public void ModelSelectionIsMultilingualAndDefaultIsSmall()
    {
        using var http = new HttpClient(); var settings = new AppSettings(); var models = new LocalModelManager(settings, http);
        Assert.Equal("small", models.Selected.Id);
        foreach (var model in LocalModelManager.Catalog) { settings.LocalModelId = model.Id; Assert.Equal(model, models.Selected); Assert.DoesNotContain(".en", model.Url); }
        settings.LocalModelId = "unknown"; Assert.Throws<InvalidDataException>(() => models.Selected);
    }
    [Theory] [InlineData("cpu", true, false)] [InlineData("cpu", false, false)]
    [InlineData("auto", true, false)] [InlineData("auto", false, false)]
    [InlineData("gpu", false, false)] [InlineData("gpu", true, false)]
    public void UnverifiedGpuCannotEnableUnsafeBackend(string mode, bool available, bool expected) =>
        Assert.Equal(expected, LocalRuntime.ShouldUseGpu(mode, available));

    [Theory] [InlineData("tr")] [InlineData("en")] [InlineData("auto")]
    public async Task SilentAudioNeverFabricatesSpeechOrCallsNetwork(string language)
    {
        Directory.CreateDirectory(_settings.DataDirectory); string path = Path.Combine(_settings.DataDirectory, "silent.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(44100, 16, 2))) writer.Write(new byte[176400], 0, 176400);
        using var network = new Network(_ => throw new Exception("forbidden")); using var http = new HttpClient(network);
        using var provider = new WhisperLocalProvider(_settings, new(_settings, http));
        var result = await provider.TranscribeAsync(path, new AsyncSttOptions { Language = language });
        Assert.Empty(result.Tokens); Assert.Equal(0, network.Calls);
    }
    [Fact] public async Task EmptyAndCorruptAudioFailLocally()
    {
        Directory.CreateDirectory(_settings.DataDirectory); string path = Path.Combine(_settings.DataDirectory, "invalid.wav");
        using var http = new HttpClient(new Network(_ => throw new Exception("forbidden"))); using var provider = new WhisperLocalProvider(_settings, new(_settings, http));
        await File.WriteAllBytesAsync(path, []); await Assert.ThrowsAsync<InvalidDataException>(() => provider.TranscribeAsync(path, new()));
        await File.WriteAllBytesAsync(path, [1, 2]); await Assert.ThrowsAsync<InvalidDataException>(() => provider.TranscribeAsync(path, new()));
    }
    [Fact] public async Task DisposalAndPreCancellationDoNotStartInference()
    {
        using var http = new HttpClient(); using var provider = new WhisperLocalProvider(_settings, new(_settings, http));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TranscribeAsync("missing", new(), ct: cancel.Token));
        provider.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.TranscribeAsync("missing", new()));
    }
    [Fact] public void LegacyCredentialsAreRemovedWithoutChangingOpenAiOrUnrelatedSettings()
    {
        Directory.CreateDirectory(_settings.DataDirectory);
        var plain = System.Text.Encoding.UTF8.GetBytes("{\"SonioxApiKey\":\"synthetic-obsolete\",\"OpenAiApiKey\":\"synthetic-retained\"}");
        File.WriteAllBytes(_settings.SecretsPath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        var store = new DpapiSecretStore(_settings); Assert.Equal("synthetic-retained", store.Load().OpenAiApiKey);
        var migrated = ProtectedData.Unprotect(File.ReadAllBytes(_settings.SecretsPath), null, DataProtectionScope.CurrentUser);
        using var json = JsonDocument.Parse(migrated); Assert.False(json.RootElement.TryGetProperty("SonioxApiKey", out _));
        Assert.Equal("synthetic-retained", json.RootElement.GetProperty("OpenAiApiKey").GetString());
    }

    [Fact]
    public void ReadAudio_ResamplesStereoWavAndPcmTo16kHzMonoAndReleasesFileHandles()
    {
        Directory.CreateDirectory(_settings.DataDirectory);
        string wavPath = Path.Combine(_settings.DataDirectory, "stereo.wav");
        using (var writer = new WaveFileWriter(wavPath, new WaveFormat(44100, 16, 2)))
        {
            short[] stereo = new short[44100 * 2];
            for (int i = 0; i < 44100; i++)
            {
                short sample = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 12000);
                stereo[i * 2] = sample;
                stereo[i * 2 + 1] = sample;
            }
            byte[] bytes = new byte[stereo.Length * 2];
            Buffer.BlockCopy(stereo, 0, bytes, 0, bytes.Length);
            writer.Write(bytes, 0, bytes.Length);
        }

        string pcmPath = Path.Combine(_settings.DataDirectory, "mono.pcm");
        byte[] pcmBytes = new byte[32000]; // 1 second at 16 kHz 16-bit mono
        for (int i = 0; i < 16000; i++)
        {
            short sample = (short)(Math.Sin(2 * Math.PI * 220 * i / 16000.0) * 10000);
            BitConverter.TryWriteBytes(pcmBytes.AsSpan(i * 2, 2), sample);
        }
        File.WriteAllBytes(pcmPath, pcmBytes);

        var wavSamples = WhisperLocalProvider.ReadAudio(wavPath, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.InRange(wavSamples.Length, 15900, 16100);
        Assert.All(wavSamples, s => Assert.InRange(s, -1f, 1f));

        var pcmSamples = WhisperLocalProvider.ReadAudio(pcmPath, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(16000, pcmSamples.Length);
        Assert.All(pcmSamples, s => Assert.InRange(s, -1f, 1f));

        // Deterministic stream disposal allows immediate file deletion on Windows.
        File.Delete(wavPath);
        File.Delete(pcmPath);

        string oddPcm = Path.Combine(_settings.DataDirectory, "odd.pcm");
        File.WriteAllBytes(oddPcm, [1, 2, 3]);
        Assert.Throws<InvalidDataException>(() => WhisperLocalProvider.ReadAudio(oddPcm, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.Throws<FileNotFoundException>(() => WhisperLocalProvider.ReadAudio(Path.Combine(_settings.DataDirectory, "absent.m4a"), TimeSpan.FromMinutes(5), CancellationToken.None));
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    [InlineData("auto")]
    public async Task RuntimeInitializationFailure_IsLocalized_OffloadsCallerContext_AndValidatesLanguage(string language)
    {
        Directory.CreateDirectory(_settings.DataDirectory);
        string wavPath = Path.Combine(_settings.DataDirectory, "speech-tone.wav");
        using (var writer = new WaveFileWriter(wavPath, new WaveFormat(16000, 16, 1)))
        {
            byte[] tone = new byte[16000];
            for (int i = 0; i < 8000; i++)
                BitConverter.TryWriteBytes(tone.AsSpan(i * 2, 2), (short)8000);
            writer.Write(tone, 0, tone.Length);
        }

        using var downloadNet = new Network(_ => Task.FromResult(Response(Weights)));
        using var downloadHttp = new HttpClient(downloadNet);
        var installedManager = Manager(downloadHttp);
        await installedManager.DownloadAsync(_model);

        using var denyNet = new Network(_ => throw new Exception("forbidden during inference"));
        using var denyHttp = new HttpClient(denyNet);
        var inferenceManager = Manager(denyHttp);
        int loaderThreadId = -1;
        bool loaderWasThreadPool = false;
        string? seenRuntime = null;
        using var provider = new WhisperLocalProvider(_settings, inferenceManager, (_, requested, _) =>
        {
            loaderThreadId = Environment.CurrentManagedThreadId;
            loaderWasThreadPool = Thread.CurrentThread.IsThreadPoolThread;
            seenRuntime = requested;
            throw new DllNotFoundException("Simulated missing VC++ / native Whisper dependency");
        });

        await Assert.ThrowsAsync<ArgumentException>(() => provider.TranscribeAsync(wavPath, new AsyncSttOptions { Language = "fr" }));

        int dedicatedCallerThreadId = -1;
        Exception? captured = null;
        var uiThread = new Thread(() =>
        {
            dedicatedCallerThreadId = Environment.CurrentManagedThreadId;
            _settings.LocalRuntime = "gpu";
            try
            {
                provider.TranscribeAsync(wavPath, new AsyncSttOptions { Language = language }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        uiThread.Start();
        Assert.True(uiThread.Join(TimeSpan.FromSeconds(10)));
        var invalidOp = Assert.IsType<InvalidOperationException>(captured);
        Assert.Equal(MeetingAssistant.Core.Localization.AppText.Get("Local.RuntimeFailure"), invalidOp.Message);
        Assert.Equal("gpu", seenRuntime);
        Assert.True(loaderWasThreadPool);
        Assert.NotEqual(dedicatedCallerThreadId, loaderThreadId);
        Assert.Equal(0, denyNet.Calls);
    }

    [Fact]
    public void LegacySettingsJsonLoadsCleanlyAndLocalEnvelopesRelocalize()
    {
        Directory.CreateDirectory(_settings.DataDirectory);
        string settingsPath = Path.Combine(_settings.DataDirectory, "settings.json");
        File.WriteAllText(settingsPath, """
            {
              "SonioxApiBaseUrl": "https://api.soniox.com/v1",
              "SonioxRealtimeEndpoint": "wss://stt-rt.soniox.com/transcribe-websocket",
              "EnableLiveTranslationByDefault": true,
              "OpenAiReportModel": "gpt-5.4-mini",
              "ApplicationLanguage": "tr-TR",
              "LocalUserDisplayName": "Ece"
            }
            """);
        var loaded = AppSettings.LoadOrDefault(settingsPath);
        Assert.Equal("Ece", loaded.LocalUserDisplayName);
        Assert.Equal("small", loaded.LocalModelId);
        Assert.Equal("gpt-6-luna", loaded.OpenAiReportModel);

        var prev = MeetingAssistant.Core.Localization.AppText.Language;
        try
        {
            MeetingAssistant.Core.Localization.AppText.SetLanguage("tr-TR");
            string trError = MeetingAssistant.Core.Localization.AppText.Format("Message041",
                MeetingAssistant.Core.Localization.AppText.Get("Local.MissingModel"));
            string trProgress = MeetingAssistant.Core.Localization.AppText.Format("Local.Progress", 45);
            MeetingAssistant.Core.Localization.AppText.SetLanguage("en-US");
            Assert.Equal(
                MeetingAssistant.Core.Localization.AppText.Format("Message041",
                    MeetingAssistant.Core.Localization.AppText.Get("Local.MissingModel")),
                MeetingAssistant.Core.Localization.AppText.TranslateMessage(trError));
            Assert.Equal("Local transcription: 45%", MeetingAssistant.Core.Localization.AppText.TranslateMessage(trProgress));
        }
        finally
        {
            MeetingAssistant.Core.Localization.AppText.SetLanguage(prev);
        }
    }

    [Fact]
    public void SplitSpeechRegions_SeparatesMultiRegionAudioCapsAt28sAndSkipsSilence()
    {
        // Pure silence -> 0 regions
        Assert.Empty(WhisperLocalProvider.SplitSpeechRegions(new float[16000 * 3]));

        // Two 1s tone bursts separated by 1s silence -> 2 distinct monotonic regions
        var twoRegions = new float[16000 * 3];
        for (int i = 0; i < 16000; i++) twoRegions[i] = 0.25f * MathF.Sin(2 * MathF.PI * 440 * i / 16000f);
        for (int i = 32000; i < 48000; i++) twoRegions[i] = 0.25f * MathF.Sin(2 * MathF.PI * 440 * i / 16000f);
        var regions = WhisperLocalProvider.SplitSpeechRegions(twoRegions);
        Assert.Equal(2, regions.Count);
        Assert.True(regions[1].StartSample > regions[0].StartSample);

        // Continuous 35s tone -> capped at 28s max per region (2 regions)
        var longTone = new float[16000 * 35];
        for (int i = 0; i < longTone.Length; i++) longTone[i] = 0.2f * MathF.Sin(2 * MathF.PI * 440 * i / 16000f);
        var capped = WhisperLocalProvider.SplitSpeechRegions(longTone);
        Assert.Equal(2, capped.Count);
        Assert.All(capped, r => Assert.True(r.Length <= 16000 * 28));
    }

    private sealed class CountingSyncContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); base.Post(d, state); }
    }
    public void Dispose() { if (Directory.Exists(_settings.DataDirectory)) Directory.Delete(_settings.DataDirectory, true); }
}
