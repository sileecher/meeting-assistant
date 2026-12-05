using System.Windows;
using MeetingAssistant.Core;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Wpf.ViewModels;
using MeetingAssistant.Wpf.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Wpf;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private Mutex? _instance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        var settings = AppSettings.LoadOrDefault();
        Presentation.LocalizationService.Instance.Apply(settings.ApplicationLanguage);
        base.OnStartup(e);

        _instance = new Mutex(initiallyOwned: true, @"Local\MeetingAssistant", out bool firstInstance);
        if (!firstInstance)
        {
            _instance.Dispose();
            _instance = null;
            ConfirmationDialog.ShowMessage(AppText.Get("Message001"), AppText.Get("Message002"));
            Shutdown();
            return;
        }

        if (Environment.GetEnvironmentVariable("MEETING_ASSISTANT_BINDING_LOG") is { Length: > 0 } bindingLog)
        {
            var trace = System.Diagnostics.PresentationTraceSources.DataBindingSource;
            trace.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(bindingLog));
            trace.Switch.Level = System.Diagnostics.SourceLevels.Error;
            System.Diagnostics.Trace.AutoFlush = true;
        }
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug().SetMinimumLevel(LogLevel.Information));
        services.AddMeetingAssistantCore(settings);

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();

        try
        {
            var repo = _serviceProvider.GetRequiredService<IMeetingRepository>();
            await repo.InitializeAsync();

            var orchestrator = _serviceProvider.GetRequiredService<JobOrchestrator>();
            await orchestrator.RecoverPendingJobsAsync();
        }
        catch (Exception ex)
        {
            ConfirmationDialog.ShowMessage(
                AppText.Format("Message003", (ex.Message)),
                AppText.Get("Message004"));
            Shutdown(1);
            return;
        }

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();

        var vm = _serviceProvider.GetRequiredService<MainViewModel>();
        await vm.InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _serviceProvider?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            _instance?.ReleaseMutex();
            _instance?.Dispose();
            base.OnExit(e);
        }
    }
}
