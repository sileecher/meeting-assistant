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
        base.OnStartup(e);

        _instance = new Mutex(initiallyOwned: true, @"Local\MeetingAssistant", out bool firstInstance);
        if (!firstInstance)
        {
            _instance.Dispose();
            _instance = null;
            MessageBox.Show("Meeting Assistant zaten açık.", "Meeting Assistant");
            Shutdown();
            return;
        }

        var settings = AppSettings.LoadOrDefault();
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
            MessageBox.Show(
                $"Başlangıç başlatma hatası: {ex.Message}",
                "Meeting Assistant",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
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
