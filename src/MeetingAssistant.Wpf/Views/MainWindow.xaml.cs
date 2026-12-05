using System.ComponentModel;
using System.Windows;
using MeetingAssistant.Wpf.ViewModels;

namespace MeetingAssistant.Wpf.Views;

public partial class MainWindow : Window
{
    private bool _closingAfterRecording;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.EvidenceSegmentRequested += (_, segment) =>
        {
            TranscriptList.SelectedItem = segment;
            TranscriptList.ScrollIntoView(segment);
        };
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || DataContext is not MainViewModel viewModel ||
            (!viewModel.HasRecordingSession && !viewModel.StartCaptureCommand.IsRunning && !viewModel.StopCaptureCommand.IsRunning && !viewModel.ImportAudioFileCommand.IsRunning))
            return;

        e.Cancel = true;
        if (_closingAfterRecording)
            return;

        _closingAfterRecording = true;
        try
        {
            if (viewModel.ImportAudioFileCommand.ExecutionTask is { } import) await import;
            if (viewModel.StartCaptureCommand.ExecutionTask is { } start)
                await start;
            if (viewModel.StopCaptureCommand.IsRunning && viewModel.StopCaptureCommand.ExecutionTask is { } stop)
                await stop;
            else if (viewModel.HasRecordingSession)
                await viewModel.StopCaptureCommand.ExecuteAsync(null);
            if (!viewModel.HasRecordingSession)
                _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        catch (Exception)
        {
            viewModel.WarningBanner = AppText.Get("Recording.StopFailed");
        }
        finally
        {
            _closingAfterRecording = false;
        }
    }
}
