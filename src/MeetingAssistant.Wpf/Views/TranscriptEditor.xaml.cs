using System.Windows;
using System.Windows.Controls;
using MeetingAssistant.Wpf.ViewModels;

namespace MeetingAssistant.Wpf.Views;

public partial class TranscriptEditor : Window
{
    private string? _choice;

    public TranscriptEditor(MainViewModel vm, CaptionDisplayItem row)
    {
        InitializeComponent();
        DataContext = row;
        DisplayName.Text = row.SpeakerName;
        SelectedManualSpeaker.ItemsSource = vm.TranscriptSpeakers.Where(s => s.SpeakerId != row.SpeakerId).ToList();
    }

    private void SelectSpeaker(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedManualSpeaker.SelectedItem is SpeakerItemViewModel speaker)
            ManualSpeakerName.Text = speaker.DisplayName;
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        _choice = (string)((Button)sender).Tag;
        if ((_choice == "Rename" && string.IsNullOrWhiteSpace(DisplayName.Text)) ||
            (_choice == "Assign" && string.IsNullOrWhiteSpace(ManualSpeakerName.Text)))
        {
            Validation.Text = AppText.Get("Local.SpeakerName");
            return;
        }
        DialogResult = true;
    }

    public async Task ApplyAsync(MainViewModel vm, CaptionDisplayItem row)
    {
        switch (_choice)
        {
            case "Rename":
                await vm.RenameFromTranscriptAsync(row, DisplayName.Text);
                break;
            case "Assign":
                vm.ManualSpeakerName = ManualSpeakerName.Text.Trim();
                await vm.AssignSegmentSpeakerCommand.ExecuteAsync(row);
                break;
            case "Split":
                vm.SplitTargetWordText = SplitTargetWordText.Text;
                await vm.SplitSegmentCommand.ExecuteAsync(row);
                break;
            case "Merge":
                await vm.MergeWithNextSegmentCommand.ExecuteAsync(row);
                break;
            case "Include":
                await vm.ToggleSegmentInReportCommand.ExecuteAsync(row);
                break;
            case "Mask":
                await vm.ToggleSegmentRedactedCommand.ExecuteAsync(row);
                break;
        }
    }
}
