using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingAssistant.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMeetingAssistantCore(
        this IServiceCollection services,
        AppSettings? customSettings = null)
    {
        var settings = customSettings ?? new AppSettings();
        services.AddSingleton(settings);
        services.AddSingleton<ISecretStore, DpapiSecretStore>();
        services.AddSingleton<ISonioxSecretStore, DpapiSonioxSecretStore>();
        services.AddSingleton<IMeetingRepository, SqliteMeetingRepository>();

        // Explicit model retrieval and explicitly authorized OpenAI / opt-in Soniox Async only.
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(10) });

        // Audio / WASAPI engine services
        services.AddSingleton<AppProcessEnumerator>();
        services.AddSingleton<AudioDeviceWatcher>();
        services.AddSingleton<SileroVadProcessor>();
        services.AddSingleton<MediaFoundationEncoderService>();
        services.AddSingleton<WasapiDualCaptureEngine>();
        services.AddSingleton<AudioPlaybackService>();

        // AI Provider adapters
        services.AddSingleton<LocalModelManager>();
        services.AddSingleton<IAsyncSttProvider, WhisperLocalProvider>();
        services.AddSingleton<ISpeakerDiarizer, SherpaOnnxDiarizer>();
        services.AddSingleton<IVoiceProfileProtector, DpapiVoiceProfileProtector>();
        services.AddSingleton<IVoiceEmbeddingExtractor, SherpaOnnxVoiceEmbeddingExtractor>();
        services.AddSingleton<LocalVoiceProfileService>();
        services.AddSingleton<IReportProvider, OpenAiGpt54MiniProvider>();
        services.AddSingleton(sp => new SonioxAsyncClient(
            SonioxAsyncClient.CreateHardenedHttpClient(),
            sp.GetRequiredService<AppSettings>().SonioxAsyncApiBaseUrl));
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SonioxAsyncCoordinator>>();
            return new SonioxAsyncCoordinator(
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<ISonioxSecretStore>(),
                sp.GetRequiredService<IMeetingRepository>(),
                sp.GetRequiredService<SonioxAsyncClient>(),
                msg => Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "{Message}", msg));
        });

        // Pipeline engines & exporter
        services.AddSingleton<TranscriptPostProcessor>();
        services.AddSingleton<ReportValidator>();
        services.AddSingleton<JobOrchestrator>();
        services.AddSingleton<ReportExporter>();

        return services;
    }
}
