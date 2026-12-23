using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Wpf.ViewModels;

public sealed record PendingName(CaptionDisplayItem Row, string Name, string Quote)
{
    public string Label => $"{Row.SpeakerName} → {Name}    ·    {Row.TimestampText}    “{Quote}”";
}

public partial class MainViewModel
{
    [ObservableProperty] private IReadOnlyList<CaptionDisplayItem> _transcriptRows = [];
    public ObservableCollection<PendingName> NameSuggestions { get; } = [];

    private void LoadNameSuggestions(BilingualMeetingReport report)
    {
        var rows = _allLoadedCaptions.ToDictionary(c => c.SegmentId);
        foreach (var suggestion in report.SpeakerNameSuggestions)
        {
            if (!rows.TryGetValue(suggestion.SegmentId, out var row) || row.IsRedacted ||
                row.IsExcluded || row.IsFiller || row.SpeakerId is null ||
                !SpeakerNameReview.IsSupported(suggestion, row.OriginalText) ||
                TranscriptSpeakers.Any(s => string.Equals(s.DisplayName, suggestion.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            NameSuggestions.Add(new(row, suggestion.Name, suggestion.Quote));
        }
    }

    [RelayCommand]
    private void DismissName(PendingName item) => NameSuggestions.Remove(item);

    [RelayCommand]
    private async Task AcceptNameAsync(PendingName item)
    {
        if (!NameSuggestions.Contains(item)) return;
        var meetingId = SelectedMeeting?.Id;
        var version = _loadedReportRecord?.Version;
        var remaining = NameSuggestions.Where(x => x != item).ToArray();
        await RenameFromTranscriptAsync(item.Row, item.Name);
        // A rename invalidates the old report. Keep independently supported proposals in this review session.
        if (SelectedMeeting?.Id != meetingId || _loadedReportRecord?.Version != version ||
            !IsReportStale || IsReportWithheldDueToRedaction || NameSuggestions.Count > 0) return;
        foreach (var other in remaining)
            if (_allLoadedCaptions.Contains(other.Row) &&
                !TranscriptSpeakers.Any(s => string.Equals(s.DisplayName, other.Name, StringComparison.OrdinalIgnoreCase)))
                NameSuggestions.Add(other);
    }

    public async Task RenameFromTranscriptAsync(CaptionDisplayItem row, string name)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting() || row.SpeakerId is null ||
            !_allLoadedCaptions.Contains(row) || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
            return;
        if (TranscriptSpeakers.Any(s => s.SpeakerId != row.SpeakerId &&
            string.Equals(s.DisplayName, name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            WarningBanner = AppText.Get("Transcript.NameTaken");
            return;
        }
        try
        {
            await _repository.RenameSpeakerAsync(row.SpeakerId, name.Trim());
            if (SelectedMeeting?.Id == meeting.Id) await LoadMeetingDetailAsync(meeting);
        }
        catch (Exception ex) { WarningBanner = ex.Message; }
    }
}
