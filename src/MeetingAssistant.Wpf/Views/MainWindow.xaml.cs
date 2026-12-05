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
            (!viewModel.IsRecording && !viewModel.StartCaptureCommand.IsRunning))
            return;

        e.Cancel = true;
        if (_closingAfterRecording)
            return;

        _closingAfterRecording = true;
        try
        {
            if (viewModel.StartCaptureCommand.ExecutionTask is { } start)
                await start;
            if (viewModel.StopCaptureCommand.IsRunning && viewModel.StopCaptureCommand.ExecutionTask is { } stop)
                await stop;
            else if (viewModel.IsRecording)
                await viewModel.StopCaptureCommand.ExecuteAsync(null);
            if (!viewModel.IsRecording)
                _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        finally
        {
            _closingAfterRecording = false;
        }
    }
}
