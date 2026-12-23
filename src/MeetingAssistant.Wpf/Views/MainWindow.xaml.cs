using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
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
            TranscriptList.Reveal(segment.SegmentId);
        };
    }

    private void UpdateMatches(object? sender, EventArgs e)
    {
        int n = TranscriptList.MatchCount;
        PreviousMatch.IsEnabled = NextMatch.IsEnabled = n > 0;
        ResultCount.Text = string.IsNullOrWhiteSpace(TranscriptList.Query) ? ""
            : n == 0 ? AppText.Get("Transcript.Empty") : $"{TranscriptList.CurrentMatch} / {n}";
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => TranscriptList.Move(-1);
    private void NextClick(object sender, RoutedEventArgs e) => TranscriptList.Move(1);

    private void ClearTranscriptFilters(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        SearchBox.Clear();
        vm.TranscriptSearchQuery = "";
        vm.TranscriptSpeakerFilter = null;
        vm.HideFillers = vm.HideExcludedSpeech = vm.ShowReviewNeededOnly = false;
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) SearchBox.Clear();
        else if (e.Key == Key.Enter)
        {
            bool pending = TranscriptList.Query != SearchBox.Text;
            SearchBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            if (!pending) TranscriptList.Move(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        }
        else return;
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && SearchBox.IsVisible)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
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
