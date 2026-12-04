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
        services.AddSingleton<IMeetingRepository, SqliteMeetingRepository>();

        // HTTP client shared by Soniox Async & OpenAI GPT-5.4 mini adapters
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(10) });

        // Audio / WASAPI engine services
        services.AddSingleton<AppProcessEnumerator>();
        services.AddSingleton<AudioDeviceWatcher>();
        services.AddSingleton<SileroVadProcessor>();
        services.AddSingleton<MediaFoundationEncoderService>();
        services.AddSingleton<WasapiDualCaptureEngine>();
        services.AddSingleton<AudioPlaybackService>();

        // AI Provider adapters
        services.AddTransient<SonioxRealtimeV6Client>();
        services.AddSingleton<Func<IRealtimeTranslationProvider>>(sp =>
            () => sp.GetRequiredService<SonioxRealtimeV6Client>());
        services.AddSingleton<IAsyncSttProvider, SonioxAsyncV6Provider>();
        services.AddSingleton<IReportProvider, OpenAiGpt54MiniProvider>();

        // Pipeline engines & exporter
        services.AddSingleton<TranscriptPostProcessor>();
        services.AddSingleton<ReportValidator>();
        services.AddSingleton<LiveSessionCoordinator>();
        services.AddSingleton<JobOrchestrator>();
        services.AddSingleton<ReportExporter>();

        return services;
    }
}
