using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Wpf.Presentation;

namespace MeetingAssistant.Wpf.ViewModels;

public sealed record ReportRow(string Text, string Assignee, string DueDate, string Review,
    IReadOnlyList<EvidenceCitation> Evidence);
public sealed record ReportSection(string Title, IReadOnlyList<ReportRow> Rows, bool IsActionItems = false);
public sealed record SavedTask(MeetingRecord Meeting, ReportRow Row, string AssigneeKey = "");
public sealed record FilterOption(string Id, string Label);

public partial class MainViewModel
{
    [ObservableProperty] private string _currentPage = "Home";
    [ObservableProperty] private string _historySearch = "";
    [ObservableProperty] private string _historyStatus = "All";
    [ObservableProperty] private bool _oldestFirst;
    [ObservableProperty] private string _taskSearch = "";
    [ObservableProperty] private string _taskAssignee = "All";
    [ObservableProperty] private string _applicationLanguage = "tr-TR";
    private bool _changingLanguage;
    private readonly List<(MeetingRecord Meeting, BilingualMeetingReport Report)> _taskReports = new();
    public string SelectedMeetingTitle => SelectedMeeting?.Title ?? AppText.Get("Message162");
    [ObservableProperty] private string _selectedMeetingTitleDraft = "";
    [ObservableProperty] private int _reportLanguageIndex;
    [ObservableProperty] private int _detailTabIndex;
    [ObservableProperty] private int _completedReportCount;
    [ObservableProperty] private int _actionItemCount;
    [ObservableProperty] private bool _isDetailLoading;
    [ObservableProperty] private string _recordingDurationText = "00:00:00";
    [ObservableProperty] private string _processingMessage = "";
    private readonly HashSet<string> _pendingAnalysis = new();
    private readonly ObservableCollection<SavedTask> _savedTasks = new();
    private readonly System.Diagnostics.Stopwatch _recordingClock = new();
    private System.Windows.Threading.DispatcherTimer? _recordingTimer;
    private int _overviewVersion;

    public ICollectionView HistoryView => CollectionViewSource.GetDefaultView(Meetings);
    public ICollectionView TasksView => CollectionViewSource.GetDefaultView(_savedTasks);
    public ObservableCollection<MeetingRecord> RecentMeetings { get; } = new();
    public ObservableCollection<ReportSection> ReportSections { get; } = new();
    public ObservableCollection<ReportSection> TurkishReportSections { get; } = new();
    public ObservableCollection<ReportSection> EnglishReportSections { get; } = new();
    public ObservableCollection<FilterOption> TaskAssignees { get; } = new();
    public ObservableCollection<FilterOption> HistoryStatuses { get; } = new();
    public int TotalMeetingCount => Meetings.Count;
    public bool HasMeetings => Meetings.Count > 0;
    public bool HasTasks => _savedTasks.Count > 0;
    public bool HasReport => _loadedReport is not null && !IsReportWithheldDueToRedaction && HasLoadedMeeting();
    public bool RequiresApplication => SelectedCaptureMode != CaptureMode.MicOnly;
    public bool HasRecordingSession => IsRecording || _activeRecordingMeeting is not null;
    public bool CanSetup => _activeRecordingMeeting is null && !IsRecording && !StartCaptureCommand.IsRunning && !StopCaptureCommand.IsRunning && !ImportAudioFileCommand.IsRunning;
    public bool CanAnalyze => HasLoadedMeeting() && SelectedMeeting is { } m && !_pendingAnalysis.Contains(m.Id)
        && m.Status is not (MeetingStatus.Encoding or MeetingStatus.Transcribing or MeetingStatus.Summarizing or MeetingStatus.NoSpeech or MeetingStatus.Live);
    public bool CanExport => HasLoadedMeeting() && !IsDetailLoading;
    public bool CanExportWav => CanExport && SelectedMeeting is { } meeting &&
        (JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new()).Any(t => System.IO.File.Exists(t.PcmPath) && System.IO.File.Exists(t.MetaPath));
    public bool IsProcessing => SelectedMeeting?.Status is MeetingStatus.Encoding or MeetingStatus.Transcribing or MeetingStatus.Summarizing
        || SelectedMeeting is { } m && _pendingAnalysis.Contains(m.Id);
    public string SelectedStatusText => SelectedMeeting is null ? AppText.Get("Message162") : PresentationLabels.Status(SelectedMeeting.Status);
    public string SelectedDurationText => PresentationLabels.Duration(SelectedMeeting?.DurationMs ?? 0);
    public string ActiveMeetingTitle => _activeRecordingMeeting?.Title ?? MeetingTitle;
    public string ActiveAudioSource => PresentationLabels.Capture(_activeRecordingMeeting?.CaptureMode ?? SelectedCaptureMode)
        + (_activeRecordingMeeting?.TargetAppName is { } app ? $" · {app}" : "");
    public string ProviderSummary => AppText.Format("Message164", _settings.OpenAiReportModel);
    public string StorageDirectory => _settings.RecordingsDirectory;

    public bool UseDarkTheme
    {
        get => _settings.UseDarkTheme;
        set
        {
            if (value == _settings.UseDarkTheme) return;
            var previous = _settings.UseDarkTheme;
            _settings.UseDarkTheme = value;
            try
            {
                _settings.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _settings.UseDarkTheme = previous;
                WarningBanner = AppText.Format("ThemeSaveError", ex.Message);
                OnPropertyChanged();
                return;
            }
            ThemeService.Apply(value);
            OnPropertyChanged();
        }
    }

    private void InitializePresentation()
    {
        LocalizationService.Instance.Apply(_settings.ApplicationLanguage);
        _changingLanguage = true;
        ApplicationLanguage = AppText.Language;
        _changingLanguage = false;
        var ownerDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        EventHandler? onLangChanged = null;
        onLangChanged = (_, _) =>
        {
            if (ownerDispatcher.HasShutdownStarted || ownerDispatcher.HasShutdownFinished)
            {
                LocalizationService.Instance.LanguageChanged -= onLangChanged;
                return;
            }
            if (ownerDispatcher.CheckAccess()) RefreshLanguage();
            else ownerDispatcher.BeginInvoke(new Action(RefreshLanguage));
        };
        LocalizationService.Instance.LanguageChanged += onLangChanged;
        RefreshFilterLabels();
        HistoryView.Filter = value => value is MeetingRecord m
            && m.Title.Contains(HistorySearch.Trim(), StringComparison.CurrentCultureIgnoreCase)
            && (HistoryStatus == "All" || m.Status.ToString() == HistoryStatus);
        SortHistory();
        TasksView.Filter = value => value is SavedTask t
            && (TaskAssignee == "All" || t.AssigneeKey == TaskAssignee)
            && $"{t.Row.Text} {t.Row.Assignee} {t.Row.DueDate} {t.Meeting.Title}".Contains(TaskSearch.Trim(), StringComparison.CurrentCultureIgnoreCase);
        ((INotifyPropertyChanged)StartCaptureCommand).PropertyChanged += (_, _) => NotifySetupAvailability();
        ((INotifyPropertyChanged)StopCaptureCommand).PropertyChanged += (_, _) => NotifySetupAvailability();
        ((INotifyPropertyChanged)ImportAudioFileCommand).PropertyChanged += (_, _) => NotifySetupAvailability();
    }

    private void NotifySetupAvailability()
    {
        OnPropertyChanged(nameof(CanSetup));
        StartCaptureCommand.NotifyCanExecuteChanged();
        ImportAudioFileCommand.NotifyCanExecuteChanged();
    }

    partial void OnApplicationLanguageChanged(string value)
    {
        if (_changingLanguage) return;
        if (!LocalizationService.Instance.SaveAndApply(_settings, value, out var error))
        {
            _changingLanguage = true;
            ApplicationLanguage = AppText.Language;
            _changingLanguage = false;
            WarningBanner = error;
        }
    }

    private void RefreshFilterLabels()
    {
        var selected = HistoryStatus;
        HistoryStatuses.Clear();
        HistoryStatuses.Add(new("All", AppText.Get("All")));
        foreach (var status in Enum.GetValues<MeetingStatus>()) HistoryStatuses.Add(new(status.ToString(), PresentationLabels.Status(status)));
        HistoryStatus = selected;
        OnPropertyChanged(nameof(HistoryStatus));
    }

    private void RefreshLanguage()
    {
        _changingLanguage = true;
        ApplicationLanguage = AppText.Language;
        _changingLanguage = false;
        RefreshFilterLabels();
        StatusText = AppText.TranslateMessage(StatusText);
        WarningBanner = string.IsNullOrEmpty(WarningBanner) ? WarningBanner : AppText.TranslateMessage(WarningBanner);
        ProcessingMessage = AppText.TranslateMessage(ProcessingMessage);
        if (IsRecording && !StopCaptureCommand.IsRunning) StatusText = AppText.Format("Message101", ActiveAudioSource);
        PlaybackTimeText = AppText.TranslateMessage(PlaybackTimeText);
        RefreshApiKeysBadge();
        foreach (var speaker in ActiveSpeakers.Concat(FilteredSpeakers)) speaker.RefreshLanguage();
        _allLoadedCaptions = _allLoadedCaptions.Select(c => c with { ReviewLabel = c.ReviewLabel is null ? null : AppText.TranslateMessage(c.ReviewLabel) }).ToList();
        ApplyTranscriptFilter();
        var evidence = ReportEvidence.Select(c => c with { ReviewLabel = c.ReviewLabel is null ? null : AppText.TranslateMessage(c.ReviewLabel) }).ToArray();
        ReportEvidence.Clear(); foreach (var row in evidence) ReportEvidence.Add(row);
        for (int i = 0; i < DiagnosticsLog.Count; i++)
        {
            var line = DiagnosticsLog[i]; var start = line.IndexOf("] ", StringComparison.Ordinal);
            if (start >= 0) DiagnosticsLog[i] = line[..(start + 2)] + AppText.TranslateMessage(line[(start + 2)..]);
        }
        RebuildTasks();
        BuildReportSections();
        HistoryView.Refresh();
        foreach (var name in new[] { nameof(ProviderSummary), nameof(SelectedMeetingTitle), nameof(SelectedMeeting), nameof(SelectedCaptureMode), nameof(SelectedApp) }) OnPropertyChanged(name);
        NotifyDetail();
    }

    partial void OnHistorySearchChanged(string value) => HistoryView.Refresh();
    partial void OnHistoryStatusChanged(string value) => HistoryView.Refresh();
    partial void OnOldestFirstChanged(bool value) => SortHistory();
    partial void OnTaskSearchChanged(string value) => TasksView.Refresh();
    partial void OnTaskAssigneeChanged(string value) => TasksView.Refresh();
    partial void OnReportLanguageIndexChanged(int value) => BuildReportSections();
    partial void OnSelectedCaptureModeChanged(CaptureMode value)
    {
        OnPropertyChanged(nameof(RequiresApplication));
        if (CurrentPage == "New") WarningBanner = RequiresApplication ? AppText.TranslateMessage(SelectedApp?.WarningMessage) : null;
    }
    partial void OnIsRecordingChanged(bool value)
    {
        if (value)
        {
            CurrentPage = "Active";
            _recordingTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1),
                System.Windows.Threading.DispatcherPriority.Background, (_, _) => RecordingDurationText = TimeSpan.FromMilliseconds(_captureEngine.ElapsedDurationMs).ToString(@"hh\:mm\:ss"), Application.Current.Dispatcher);
            _recordingTimer.Start();
        }
        else { _recordingTimer?.Stop(); _recordingClock.Stop(); CurrentPage = "Detail"; }
        OnPropertyChanged(nameof(CanSetup));
        OnPropertyChanged(nameof(HasRecordingSession));
        StartCaptureCommand.NotifyCanExecuteChanged();
        ImportAudioFileCommand.NotifyCanExecuteChanged();
        NotifyDetail();
    }

    private void SortHistory()
    {
        using (HistoryView.DeferRefresh())
        {
            HistoryView.SortDescriptions.Clear();
            HistoryView.SortDescriptions.Add(new(nameof(MeetingRecord.CreatedAt), OldestFirst ? ListSortDirection.Ascending : ListSortDirection.Descending));
        }
    }

    [RelayCommand] private void Navigate(string page)
    {
        CurrentPage = page == "New" && HasRecordingSession ? "Active" : page;
        if (CurrentPage == "New") WarningBanner = RequiresApplication ? AppText.TranslateMessage(SelectedApp?.WarningMessage) : null;
    }
    [RelayCommand] private void ReturnToRecording() => CurrentPage = "Active";
    [RelayCommand] private void OpenMeeting(MeetingRecord? meeting)
    {
        if (HasRecordingSession) { CurrentPage = "Active"; return; }
        if (meeting is null) return;
        SelectedMeeting = meeting;
        CurrentPage = "Detail";
    }
    [RelayCommand] private void OpenTask(SavedTask? task)
    {
        if (task is null) return;
        OpenMeeting(task.Meeting);
        DetailTabIndex = 2;
    }
    [RelayCommand] private void OpenEvidence(EvidenceCitation? evidence)
    {
        if (evidence is null || !HasLoadedMeeting()) return;
        // Evidence links only resolve within the transcript version/run they were generated from.
        if (!string.IsNullOrWhiteSpace(_loadedReport?.TranscriptRunId) &&
            !string.IsNullOrWhiteSpace(SelectedMeeting?.ActiveTranscriptRunId) &&
            !string.Equals(_loadedReport.TranscriptRunId, SelectedMeeting.ActiveTranscriptRunId, StringComparison.Ordinal))
        {
            WarningBanner = AppText.Get("Report.EvidenceVersionMismatch");
            return;
        }
        var segment = _allLoadedCaptions.FirstOrDefault(c => c.SegmentId == evidence.SegmentId);
        if (segment is null ||
            (!_loadedReport!.WasMasked && !string.IsNullOrWhiteSpace(evidence.Quote) &&
             !segment.OriginalText.Contains(evidence.Quote, StringComparison.Ordinal)))
        {
            WarningBanner = AppText.Get("Message168");
            return;
        }
        TranscriptSearchQuery = "";
        TranscriptSpeakerFilter = null;
        HideFillers = false;
        HideExcludedSpeech = false;
        ShowReviewNeededOnly = false;
        DetailTabIndex = 0;
        EvidenceSegmentRequested?.Invoke(this, segment);
        PlaySegment(segment);
    }
    public event EventHandler<CaptionDisplayItem>? EvidenceSegmentRequested;

    private void NotifyDetail()
    {
        foreach (var name in new[] { nameof(CanAnalyze), nameof(CanRegroupSoniox), nameof(CanExport), nameof(CanExportWav), nameof(IsProcessing), nameof(SelectedStatusText), nameof(SelectedDurationText), nameof(HasReport), nameof(ActiveMeetingTitle), nameof(ActiveAudioSource), nameof(IsVoiceProfilesEnabled), nameof(HasSavedVoiceProfiles) })
            OnPropertyChanged(name);
    }

    private async Task RefreshOverviewAsync()
    {
        int version = ++_overviewVersion;
        var meetings = Meetings.ToArray();
        var reports = new Dictionary<string, BilingualMeetingReport>();
        foreach (var meeting in meetings)
        {
            var stored = await _repository.GetLatestReportAsync(meeting.Id);
            if (version != _overviewVersion) return;
            if (stored is null) continue;
            try
            {
                if (JsonSerializer.Deserialize<BilingualMeetingReport>(stored.ReportJson) is { } report)
                {
                    var segs = await _repository.GetSegmentsAsync(meeting.Id);
                    if (segs.Any(s => s.IsRedacted) &&
                        Core.Export.ReportExporter.ShouldWithholdStaleReportForPrivacy(report, segs, isReportStale: true))
                        continue;
                    reports[meeting.Id] = report;
                }
            }
            catch (JsonException) { AddLog(AppText.Get("Message169")); }
        }
        CompletedReportCount = reports.Count;
        ActionItemCount = reports.Values.Sum(r => r.ActionItems.Count);
        _taskReports.Clear();
        foreach (var meeting in meetings)
            if (reports.TryGetValue(meeting.Id, out var report))
                _taskReports.Add((meeting, report));
        RebuildTasks();
        RecentMeetings.Clear();
        foreach (var m in meetings.OrderByDescending(m => m.CreatedAt).Take(5)) RecentMeetings.Add(m);
        OnPropertyChanged(nameof(TotalMeetingCount)); OnPropertyChanged(nameof(HasMeetings)); OnPropertyChanged(nameof(HasTasks));
        NotifyDetail();
    }

    private void RebuildTasks()
    {
        var selected = TaskAssignee;
        _savedTasks.Clear();
        foreach (var (meeting, report) in _taskReports)
            foreach (var action in report.ActionItems) _savedTasks.Add(new(meeting, ActionRow(action, false), string.IsNullOrWhiteSpace(action.Assignee) ? "Unspecified" : "Assignee:" + action.Assignee));
        TaskAssignees.Clear(); TaskAssignees.Add(new("All", AppText.Get("All")));
        foreach (var group in _savedTasks.GroupBy(t => t.AssigneeKey).OrderBy(g => g.First().Row.Assignee)) TaskAssignees.Add(new(group.Key, group.First().Row.Assignee));
        TaskAssignee = TaskAssignees.Any(a => a.Id == selected) ? selected : "All";
        OnPropertyChanged(nameof(TaskAssignee));
    }

    private static string Present(string? value) => string.IsNullOrWhiteSpace(value) ? AppText.Get("Unspecified") : value;
    private static ReportRow ActionRow(ReportActionItem a, bool english) => new(english ? a.Task.En : a.Task.Tr,
        Present(a.Assignee), Present(a.DueDateText ?? a.DueDateIso), a.Unverified ? AppText.Get("Message172") : AppText.Get("Message173"), a.Evidence);
    private void BuildReportSections()
    {
        ReportSections.Clear();
        TurkishReportSections.Clear();
        EnglishReportSections.Clear();
        OnPropertyChanged(nameof(HasReport));
        if (_loadedReport is not { } r || IsReportWithheldDueToRedaction) return;
        foreach (var section in ProjectReportSections(r, ReportLanguageIndex == 1)) ReportSections.Add(section);
        foreach (var section in ProjectReportSections(r, false)) TurkishReportSections.Add(section);
        foreach (var section in ProjectReportSections(r, true)) EnglishReportSections.Add(section);
    }

    private static IReadOnlyList<ReportSection> ProjectReportSections(BilingualMeetingReport r, bool en)
    {
        var sections = new List<ReportSection>();
        string Text(LocalizedText t) => en ? t.En : t.Tr;
        ReportRow Row(LocalizedText text, ReportEvidenceItem? item = null) => new(Text(text), "", "",
            item?.Unverified == true ? AppText.Get("Message174") : "", item?.Evidence ?? new());
        string Heading(string key) => AppText.Get(key, en ? "en-US" : "tr-TR");
        void Add(string key, IEnumerable<ReportRow> rows) => sections.Add(new(Heading(key), rows.ToArray(), key == "ReportActions"));
        Add("ReportSummary", new[] { new ReportRow(Text(r.ExecutiveSummary), "", "", "", r.ExecutiveSummaryEvidence) });
        Add("ReportTopics", r.Topics.SelectMany(t => new[] { new ReportRow(Text(t.Title) + "\n" + Text(t.Summary), "", "", t.Unverified ? AppText.Get("Report.SemanticCheckRequired") : "", t.Evidence) }
            .Concat(t.Viewpoints.Select(v => Row(new LocalizedText { Tr = v.SpeakerName + ": " + v.Stance.Tr, En = v.SpeakerName + ": " + v.Stance.En }, v)))));
        Add("ReportDecisions", r.Decisions.Select(d => Row(d.Text, d)));
        Add("ReportActions", r.ActionItems.Select(a => ActionRow(a, en)));
        Add("ReportConsensus", r.ConsensusPoints.Select(d => Row(d.Text, d)));
        Add("ReportDisagreements", r.Disagreements.Select(d => Row(d.Text, d)));
        Add("ReportQuestions", r.OpenQuestions.Select(d => Row(d.Text, d)));
        return sections;
    }
}

public static class PresentationLabels
{
    public static string Capture(CaptureMode mode) => mode switch { CaptureMode.MicOnly => AppText.Get("Message188"), CaptureMode.LoopbackOnly => AppText.Get("Message189"), CaptureMode.DualLoopbackAndMic => AppText.Get("Message190"), _ => AppText.Get("Message191") };
    public static string Duration(long ms) => ms > 0 ? TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss") : AppText.Get("Message192");
    public static string Status(MeetingStatus status) => status switch
    {
        MeetingStatus.Live => AppText.Get("Message193"), MeetingStatus.Recorded => AppText.Get("Message194"), MeetingStatus.Encoding => AppText.Get("Message195"),
        MeetingStatus.Transcribing => AppText.Get("Message196"), MeetingStatus.TranscriptReady => AppText.Get("Message197"), MeetingStatus.Summarizing => AppText.Get("Message198"),
        MeetingStatus.Completed => AppText.Get("Message199"), MeetingStatus.Failed => AppText.Get("Message200"), MeetingStatus.NoSpeech => AppText.Get("Message201"), _ => status.ToString()
    };
}
