using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using MeetingAssistant.Wpf.Views;
using Microsoft.Win32;

namespace MeetingAssistant.Wpf.ViewModels;

public sealed record CaptionDisplayItem(
    long SegmentId,
    long StartMs,
    long EndMs,
    string TimestampText,
    string SpeakerName,
    string OriginalLanguage,
    string OriginalText,
    string? TranslatedText,
    bool IsFiller = false,
    bool IsExcluded = false,
    string? ReviewLabel = null,
    bool IsSegmentExcluded = false,
    bool CanChangeReportInclusion = false,
    string? SpeakerId = null)
{
    public string ReportActionLabel => IsSegmentExcluded ? AppText.Get("Message070") : AppText.Get("Message071");
}

public partial class SpeakerItemViewModel : ObservableObject
{
    public string SpeakerId { get; }
    public string RawLabel { get; }
    public string ChannelLabel => AppText.Channel(SourceChannel);
    public string StatsText => AppText.Format("Message072", TimeSpan.FromMilliseconds(_durationMs), _segmentCount)
        + (_needsReview ? AppText.Get("Message073") : string.Empty);
    private readonly long _durationMs;
    private readonly int _segmentCount;
    private readonly bool _needsReview;
    public long SampleStartMs { get; }
    public long SampleEndMs { get; }
    public bool IsFiltered { get; }
    public AudioChannelKind SourceChannel { get; }

    [ObservableProperty] private string _displayName;

    public SpeakerItemViewModel(SpeakerRecord record)
    {
        SpeakerId = record.Id;
        RawLabel = record.RawLabel;
        SourceChannel = record.SourceChannel;
        _durationMs = record.TotalDurationMs;
        _segmentCount = record.SegmentCount;
        _needsReview = record.NeedsReview;
        SampleStartMs = record.SampleStartMs;
        SampleEndMs = record.SampleEndMs;
        IsFiltered = record.IsFiltered;
        _displayName = record.DisplayName;
    }
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(ChannelLabel));
        OnPropertyChanged(nameof(StatsText));
    }
}

public partial class MainViewModel : ObservableObject
{
    private readonly SemaphoreSlim _recordingLifecycle = new(1, 1);
    private CaptureSessionResult? _pendingCaptureResult;

    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly AppProcessEnumerator _processEnumerator;
    private readonly AudioDeviceWatcher _deviceWatcher;
    private readonly WasapiDualCaptureEngine _captureEngine;
    private readonly AudioPlaybackService _playbackService;
    private readonly LiveSessionCoordinator _liveCoordinator;
    private readonly JobOrchestrator _jobOrchestrator;
    private readonly IMeetingRepository _repository;
    private readonly MediaFoundationEncoderService _encoder;
    private readonly ReportValidator _validator;
    private readonly ReportExporter _exporter;

    private FloatingCaptionWindow? _floatingWindow;
    private MeetingRecord? _activeRecordingMeeting;
    private List<CaptionDisplayItem> _allLoadedCaptions = new();
    private BilingualMeetingReport? _loadedReport;
    private List<SpeakerRecord> _loadedSpeakerRecords = new();
    private List<TranscriptSegment> _loadedSegments = new();
    private string? _loadedMeetingId;
    private string? _playbackPath;
    private int _detailLoadVersion;
    private bool _updatingPlaybackFromTimer;
    private int _meetingRefreshVersion;

    public ObservableCollection<AppTargetInfo> CandidateApps { get; } = new();
    public ObservableCollection<MeetingRecord> Meetings { get; } = new();
    public ObservableCollection<CaptionDisplayItem> Captions { get; } = new();
    public ObservableCollection<SpeakerItemViewModel> ActiveSpeakers { get; } = new();
    public ObservableCollection<SpeakerItemViewModel> FilteredSpeakers { get; } = new();
    public ObservableCollection<CaptionDisplayItem> ReportEvidence { get; } = new();
    public ObservableCollection<string> DiagnosticsLog { get; } = new();

    public IReadOnlyList<CaptureMode> AvailableCaptureModes { get; } = new[]
    {
        CaptureMode.DualLoopbackAndMic,
        CaptureMode.LoopbackOnly,
        CaptureMode.MicOnly
    };

    [ObservableProperty] private string _osCapabilityBadge = string.Empty;
    [ObservableProperty] private string _apiKeysBadge = string.Empty;
    [ObservableProperty] private AppTargetInfo? _selectedApp;
    [ObservableProperty] private CaptureMode _selectedCaptureMode = CaptureMode.DualLoopbackAndMic;
    [ObservableProperty] private string _meetingTitle = AppText.Format("Message074", (DateTime.Now));
    [ObservableProperty] private string _glossaryTermsText = string.Empty;
    [ObservableProperty] private bool _localMultiSpeaker;
    [ObservableProperty] private bool _liveTranslationEnabled;

    [ObservableProperty] private MeetingRecord? _selectedMeeting;
    [ObservableProperty] private string _transcriptSearchQuery = string.Empty;
    [ObservableProperty] private bool _hideFillers;
    [ObservableProperty] private bool _hideExcludedSpeech;
    [ObservableProperty] private SpeakerItemViewModel? _mergeTargetSpeaker;
    [ObservableProperty] private SpeakerItemViewModel? _transcriptSpeakerFilter;

    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _statusText = AppText.Get("Message075");
    [ObservableProperty] private string? _warningBanner;
    [ObservableProperty] private double _remoteVuPercent;
    [ObservableProperty] private double _localVuPercent;
    [ObservableProperty] private string _remoteBytesText = AppText.Get("Message076");
    [ObservableProperty] private string _localBytesText = AppText.Get("Message077");

    [ObservableProperty] private bool _isPlayingAudio;
    [ObservableProperty] private double _playbackPositionMs;
    [ObservableProperty] private double _playbackDurationMs = 1;
    [ObservableProperty] private string _playbackTimeText = AppText.Get("Message078");
    [ObservableProperty] private bool _hasPlayableAudio;

    [ObservableProperty] private string _draftSpeaker = string.Empty;
    [ObservableProperty] private string _draftOriginalText = string.Empty;
    [ObservableProperty] private string _draftTranslatedText = string.Empty;

    [ObservableProperty] private bool _isReportStale;
    [ObservableProperty] private string _reportTurkishText = AppText.Get("Message079");
    [ObservableProperty] private string _reportEnglishText = AppText.Get("Message080");

    public MainViewModel(
        AppSettings settings,
        ISecretStore secretStore,
        AppProcessEnumerator processEnumerator,
        AudioDeviceWatcher deviceWatcher,
        WasapiDualCaptureEngine captureEngine,
        AudioPlaybackService playbackService,
        LiveSessionCoordinator liveCoordinator,
        JobOrchestrator jobOrchestrator,
        IMeetingRepository repository,
        MediaFoundationEncoderService encoder,
        ReportValidator validator,
        ReportExporter exporter)
    {
        _settings = settings;
        _secretStore = secretStore;
        _processEnumerator = processEnumerator;
        _deviceWatcher = deviceWatcher;
        _captureEngine = captureEngine;
        _playbackService = playbackService;
        _liveCoordinator = liveCoordinator;
        _jobOrchestrator = jobOrchestrator;
        _repository = repository;
        _encoder = encoder;
        _validator = validator;
        _exporter = exporter;

        _liveTranslationEnabled = settings.EnableLiveTranslationByDefault;

        bool supported = AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs();
        OsCapabilityBadge = supported
            ? $"Win Build {AppProcessEnumerator.CurrentOsBuild} • Process Loopback"
            : $"Win Build {AppProcessEnumerator.CurrentOsBuild} • Sistem Loopback Fallback";

        RefreshApiKeysBadge();

        _captureEngine.LiveAudioChunkAvailable += OnLiveAudioChunkAvailable;
        _captureEngine.HealthUpdated += OnCaptureHealthUpdated;
        _captureEngine.DurationLimitReached += (_, _) => Dispatch(() =>
        {
            WarningBanner = AppText.Get("Message081");
            StopCaptureCommand.Execute(null);
        });
        _captureEngine.RecordingInterrupted += (_, _) => Dispatch(() =>
        {
            WarningBanner = AppText.Get("Recording.Interrupted");
            if (!StopCaptureCommand.IsRunning) StopCaptureCommand.Execute(null);
        });
        _captureEngine.WarningRaised += (_, msg) => Dispatch(() => { WarningBanner = msg; AddLog(msg); });

        _playbackService.PositionUpdated += OnPlaybackPositionUpdated;

        _liveCoordinator.DraftUpdated += OnLiveDraftUpdated;
        _liveCoordinator.FinalCommitted += OnLiveFinalCommitted;
        _liveCoordinator.StatusMessage += (_, msg) => Dispatch(() => AddLog(msg));

        _jobOrchestrator.ProgressChanged += OnJobProgressChanged;
        InitializePresentation();
    }

    partial void OnSelectedAppChanged(AppTargetInfo? value)
    {
        if (CurrentPage == "New" && RequiresApplication) WarningBanner = AppText.TranslateMessage(value?.WarningMessage);
    }

    partial void OnTranscriptSearchQueryChanged(string value) => ApplyTranscriptFilter();
    partial void OnHideFillersChanged(bool value) => ApplyTranscriptFilter();
    partial void OnHideExcludedSpeechChanged(bool value) => ApplyTranscriptFilter();
    partial void OnTranscriptSpeakerFilterChanged(SpeakerItemViewModel? value) => ApplyTranscriptFilter();

    [RelayCommand]
    private void ClearTranscriptSpeakerFilter() => TranscriptSpeakerFilter = null;

    public IEnumerable<SpeakerItemViewModel> TranscriptSpeakers => ActiveSpeakers.Concat(FilteredSpeakers);

    partial void OnSelectedMeetingChanged(MeetingRecord? value)
    {
        _playbackService.Stop();
        _loadedReport = null;
        BuildReportSections();
        NotifyDetail();
        if (value is not null && !HasRecordingSession)
            _ = LoadMeetingDetailAsync(value);
    }

    partial void OnPlaybackPositionMsChanged(double value)
    {
        if (!_updatingPlaybackFromTimer && HasPlayableAudio)
            _playbackService.Seek((long)value);
    }

    public async Task InitializeAsync()
    {
        RefreshApplications();
        await RefreshMeetingsAsync();
        if (Meetings.Count > 0 && SelectedMeeting is null)
            SelectedMeeting = Meetings[0];
        AddLog(AppText.Format("Message082", (OsCapabilityBadge)));
    }

    private void RefreshApiKeysBadge()
    {
        var s = _secretStore.Load();
        var soniox = string.IsNullOrWhiteSpace(s.SonioxApiKey) ? AppText.Get("Message083") : AppText.Get("Message084");
        var openai = string.IsNullOrWhiteSpace(s.OpenAiApiKey) ? AppText.Get("Message085") : AppText.Get("Message086");
        ApiKeysBadge = AppText.Format("Message087", (soniox), (openai));
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var dlg = new SettingsWindow(_settings, _secretStore, _deviceWatcher)
        {
            Owner = Application.Current?.MainWindow
        };

        if (dlg.ShowDialog() == true)
        {
            RefreshApiKeysBadge();
            OnPropertyChanged(nameof(ProviderSummary));
            AddLog(AppText.Get("Message088"));
            StatusText = AppText.Get("Message089");
        }
    }

    [RelayCommand]
    private void OpenRecordingsFolder()
    {
        Directory.CreateDirectory(_settings.RecordingsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", _settings.RecordingsDirectory) { UseShellExecute = true });
    }

    [RelayCommand]
    private void RefreshApplications()
    {
        var previousPid = SelectedApp?.RootPid;
        CandidateApps.Clear();
        foreach (var app in _processEnumerator.GetCandidateApplications())
            CandidateApps.Add(app);

        SelectedApp = CandidateApps.FirstOrDefault(a => a.RootPid == previousPid)
            ?? CandidateApps.FirstOrDefault();

        AddLog(AppText.Format("Message090", (CandidateApps.Count)));
    }

    [RelayCommand(CanExecute = nameof(CanSetup))]
    private async Task StartCaptureAsync(CancellationToken ct)
    {
        if (IsRecording || _activeRecordingMeeting is not null || StopCaptureCommand.IsRunning || ImportAudioFileCommand.IsRunning)
            return;

        if (string.IsNullOrWhiteSpace(MeetingTitle))
        {
            WarningBanner = AppText.Get("Message091");
            return;
        }

        if (SelectedCaptureMode is CaptureMode.DualLoopbackAndMic or CaptureMode.LoopbackOnly && SelectedApp is null)
        {
            WarningBanner = AppText.Get("Message092");
            return;
        }

        if (SelectedCaptureMode == CaptureMode.FileImport || !Enum.IsDefined(SelectedCaptureMode))
        {
            WarningBanner = AppText.Get("Recording.StartFailed");
            return;
        }
        await _recordingLifecycle.WaitAsync(ct);
        try
        {
            StatusText = AppText.Get("Message093");
            _playbackService.Stop();
            _loadedMeetingId = null;
            _playbackPath = null;
            HasPlayableAudio = false;
            ++_detailLoadVersion;
            Captions.Clear();
            _allLoadedCaptions.Clear();
            ActiveSpeakers.Clear();
            FilteredSpeakers.Clear();
            ReportEvidence.Clear();
            IsReportStale = false;
            ReportTurkishText = AppText.Get("Message094");
            ReportEnglishText = AppText.Get("Message095");
            DraftOriginalText = string.Empty;
            DraftTranslatedText = string.Empty;
            WarningBanner = AppText.TranslateMessage(SelectedApp?.WarningMessage);

            var glossary = BuildGlossary();
            _activeRecordingMeeting = new MeetingRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(MeetingTitle) ? AppText.Format("Message096", (DateTime.Now)) : MeetingTitle.Trim(),
                CaptureMode = SelectedCaptureMode,
                LocalMultiSpeaker = LocalMultiSpeaker,
                TargetAppName = SelectedCaptureMode == CaptureMode.MicOnly ? null : SelectedApp?.ProcessName,
                LiveTranslationEnabled = LiveTranslationEnabled,
                PreferredLanguage = _settings.PreferredLanguage,
                Status = MeetingStatus.Live,
                GlossaryJson = JsonSerializer.Serialize(glossary)
            };

            await _repository.UpsertMeetingAsync(_activeRecordingMeeting);
            await RefreshMeetingsAsync();

            var captureOpts = new CaptureStartOptions(
                _activeRecordingMeeting.Id,
                SelectedCaptureMode,
                SelectedCaptureMode == CaptureMode.MicOnly ? null : SelectedApp,
                MicrophoneDeviceId: _settings.SelectedMicrophoneDeviceId);

            await _captureEngine.StartAsync(captureOpts, ct);
            _recordingClock.Restart();
            RecordingDurationText = "00:00:00";
            IsRecording = true;

            if (LiveTranslationEnabled)
            {
                var secrets = _secretStore.Load();
                if (!string.IsNullOrWhiteSpace(secrets.SonioxApiKey))
                {
                    try
                    {
                        using var liveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await _liveCoordinator.StartAsync(_activeRecordingMeeting, glossary, liveTimeout.Token);
                        AddLog(AppText.Get("Message097"));
                    }
                    catch (Exception ex)
                    {
                        await _liveCoordinator.StopAsync();
                        WarningBanner = AppText.Format("Message098", (ex.Message));
                    }
                }
                else
                {
                    WarningBanner = AppText.Get("Message099");
                    AddLog(AppText.Get("Message100"));
                }
            }

            IsRecording = true;
            StatusText = AppText.Format("Message101", (PresentationLabels.Capture(SelectedCaptureMode)));
            AddLog(AppText.Format("Message102", (_activeRecordingMeeting.Title), (SelectedCaptureMode)));
        }
        catch (Exception ex)
        {
            IsRecording = _captureEngine.IsRunning;
            if (!IsRecording && _activeRecordingMeeting is { } failed)
            {
                var recovered = CrashSafePcmWriter.RecoverTracks(Path.Combine(_settings.RecordingsDirectory, failed.Id));
                failed.AudioTracksJson = JsonSerializer.Serialize(recovered);
                failed.DurationMs = recovered.Count == 0 ? 0 : recovered.Max(t => t.TotalSamplesWritten * 1000 / t.SampleRate);
                failed.Status = MeetingStatus.Failed;
                failed.ErrorMessage = AppText.Get("Recording.StartFailed");
                try { await _repository.UpsertMeetingAsync(failed); }
                catch (Exception persistenceError) { AddLog(persistenceError.Message); }
                _activeRecordingMeeting = null;
            }
            WarningBanner = ex.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027)
                ? AppText.Get("Recording.DiskFull")
                : AppText.Catalog(AppText.Language).Values.Contains(ex.Message)
                    ? ex.Message : ex is IOException or UnauthorizedAccessException
                        ? AppText.Get("Recording.FileCreationFailed") : AppText.Get("Recording.StartFailed");
            StatusText = WarningBanner ?? AppText.Get("Recording.StartFailed");
            AddLog(AppText.Format("Message104", (ex.Message)));
        }
        finally
        {
            _recordingLifecycle.Release();
            OnPropertyChanged(nameof(HasRecordingSession));
            OnPropertyChanged(nameof(CanSetup));
        }
    }

    [RelayCommand]
    private async Task StopCaptureAsync()
    {
        await _recordingLifecycle.WaitAsync();
        try
        {
            if (!IsRecording && _activeRecordingMeeting is null) return;
            StatusText = AppText.Get("Message105");
            var sessionResult = _pendingCaptureResult ??= await _captureEngine.StopAsync();
            RemoteVuPercent = 0;
            LocalVuPercent = 0;

            if (_activeRecordingMeeting is not null)
            {
                var secrets = _secretStore.Load();
                bool transcribe = !string.IsNullOrWhiteSpace(secrets.SonioxApiKey);
                if (sessionResult.MeetingId != _activeRecordingMeeting.Id)
                    throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
                _activeRecordingMeeting.DurationMs = sessionResult.DurationMs;
                _activeRecordingMeeting.AudioTracksJson = JsonSerializer.Serialize(sessionResult.Tracks);
                _activeRecordingMeeting.Status = MeetingStatus.Recorded;
                if (sessionResult.Interrupted)
                {
                    transcribe = false;
                    _activeRecordingMeeting.ErrorMessage = AppText.Get("Recording.Interrupted");
                }
                try
                {
                    int expectedTracks = _activeRecordingMeeting.CaptureMode == CaptureMode.DualLoopbackAndMic ? 2 : 1;
                    if (sessionResult.Tracks.Count != expectedTracks) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
                    foreach (var track in sessionResult.Tracks)
                    {
                        AudioIntegrity.ValidateAssociation(_settings.RecordingsDirectory, _activeRecordingMeeting.Id, track);
                        AudioIntegrity.ValidatePcm(track);
                    }
                }
                catch (Exception validationError) when (validationError is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    transcribe = false;
                    _activeRecordingMeeting.Status = MeetingStatus.Failed;
                    _activeRecordingMeeting.ErrorMessage = AppText.Get("Recording.InvalidAudio");
                    WarningBanner = _activeRecordingMeeting.ErrorMessage;
                    AddLog(validationError.Message);
                }
                await _repository.UpsertMeetingAsync(_activeRecordingMeeting);
                try
                {
                    await _liveCoordinator.StopAsync();
                }
                catch (Exception ex)
                {
                    AddLog(AppText.Format("Message106", (ex.Message)));
                }
                IsRecording = false;

                AddLog(AppText.Format("Message107", (TimeSpan.FromMilliseconds(sessionResult.DurationMs)), (sessionResult.Tracks.Count)));

                if (transcribe)
                {
                    _jobOrchestrator.EnqueueMeeting(_activeRecordingMeeting.Id);
                    StatusText = AppText.Get("Message108");
                }
                else
                {
                    StatusText = _activeRecordingMeeting.ErrorMessage ?? AppText.Get("Message109");
                }

                var finishedId = _activeRecordingMeeting.Id;
                _activeRecordingMeeting = null;
                _pendingCaptureResult = null;
                await RefreshMeetingsAsync();
                SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == finishedId);
            }
            IsRecording = false;
        }
        catch (Exception ex)
        {
            IsRecording = _captureEngine.IsRunning;
            try { await _liveCoordinator.StopAsync(); }
            catch (Exception cleanupError) { AddLog(cleanupError.Message); }
            if (_activeRecordingMeeting is not null) CurrentPage = "Active";
            WarningBanner = AppText.Get("Recording.StopFailed");
            StatusText = WarningBanner;
            AddLog(AppText.Format("Message111", (ex.Message)));
        }
        finally
        {
            _recordingLifecycle.Release();
            OnPropertyChanged(nameof(CanSetup));
            OnPropertyChanged(nameof(HasRecordingSession));
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetup))]
    private async Task ImportAudioFileAsync()
    {
        if (IsRecording || StartCaptureCommand.IsRunning || StopCaptureCommand.IsRunning) return;
        var dialog = new OpenFileDialog
        {
            Title = AppText.Get("Message112"),
            Filter = AppText.Get("Message113")
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var id = Guid.NewGuid().ToString("N");
            var dir = Path.Combine(_settings.RecordingsDirectory, id);
            Directory.CreateDirectory(dir);

            var destM4a = Path.Combine(dir, "imported.m4a");
            StatusText = AppText.Get("Message114");
            var duration = await Task.Run(() => _encoder.NormalizeImportedMediaToM4a(dialog.FileName, destM4a));

            var track = new RecordedTrackMetadata(
                AudioChannelKind.Single,
                PcmPath: string.Empty,
                MetaPath: string.Empty,
                EncodedM4aPath: destM4a,
                SampleRate: 44100,
                Channels: 1,
                BitsPerSample: 16,
                StartQpcTicks: 0,
                TotalSamplesWritten: (long)(duration.TotalSeconds * 44100));

            bool transcribe = !string.IsNullOrWhiteSpace(_secretStore.Load().SonioxApiKey);
            var meeting = new MeetingRecord
            {
                Id = id,
                Title = Path.GetFileNameWithoutExtension(dialog.FileName),
                CaptureMode = CaptureMode.FileImport,
                LiveTranslationEnabled = false,
                Status = MeetingStatus.Recorded,
                DurationMs = (long)duration.TotalMilliseconds,
                AudioTracksJson = JsonSerializer.Serialize(new[] { track }),
                PlaybackAudioPath = destM4a,
                GlossaryJson = JsonSerializer.Serialize(BuildGlossary())
            };

            await _repository.UpsertMeetingAsync(meeting);
            await RefreshMeetingsAsync();
            SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == id);
            CurrentPage = "Detail";

            if (transcribe)
            {
                _jobOrchestrator.EnqueueMeeting(meeting.Id);
                StatusText = AppText.Format("Message115", (meeting.Title));
            }
            else
            {
                StatusText = AppText.Get("Message116");
            }

            AddLog(AppText.Format("Message117", (Path.GetFileName(dialog.FileName))));
        }
        catch (Exception ex)
        {
            WarningBanner = AppText.Format("Message118", (ex.Message));
            AddLog(AppText.Format("Message119", (ex.Message)));
        }
    }

    [RelayCommand]
    private async Task RunOrRefreshAnalysisAsync()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording)
            return;

        try
        {
            var meeting = await _repository.GetMeetingAsync(SelectedMeeting.Id);
            if (meeting is null || meeting.Status == MeetingStatus.Live)
                return;
            var secrets = _secretStore.Load();
            if (meeting.TranscriptSource != TranscriptSourceMode.AsyncRefined && string.IsNullOrWhiteSpace(secrets.SonioxApiKey))
            {
                WarningBanner = AppText.Get("Message120");
                return;
            }
            if (meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined && string.IsNullOrWhiteSpace(secrets.OpenAiApiKey))
            {
                WarningBanner = AppText.Get("Message121");
                return;
            }

            _pendingAnalysis.Add(meeting.Id);
            NotifyDetail();
            StatusText = _jobOrchestrator.EnqueueMeeting(meeting.Id, requestReport: true)
                ? AppText.Get("Message122") : AppText.Get("Message123");
        }
        catch (Exception ex)
        {
            if (SelectedMeeting is not null) _pendingAnalysis.Remove(SelectedMeeting.Id);
            NotifyDetail();
            WarningBanner = AppText.Format("Message124", (ex.Message));
            AddLog(AppText.Format("Message125", (ex.Message)));
        }
    }

    [RelayCommand]
    private void TogglePlayPause()
    {
        if (HasPlayableAudio)
            _playbackService.TogglePlayPause();
    }

    [RelayCommand]
    private void StopPlayback()
    {
        if (HasPlayableAudio)
            _playbackService.Stop();
    }

    [RelayCommand]
    private void PlaySegment(CaptionDisplayItem? item)
    {
        if (item is null || !HasLoadedMeeting())
            return;
        if (LoadPlayback(ResolvePlayableAudioPath(SelectedMeeting!)))
            _playbackService.SeekAndPlay(item.StartMs, item.EndMs);
    }

    [RelayCommand]
    private void PlaySpeakerSample(SpeakerItemViewModel? speaker)
    {
        if (speaker is null || !HasLoadedMeeting())
            return;
        long end = speaker.SampleEndMs > speaker.SampleStartMs ? speaker.SampleEndMs : speaker.SampleStartMs + 4000;
        if (LoadPlayback(ResolvePlayableAudioPath(SelectedMeeting!, speaker.SourceChannel)))
            _playbackService.SeekAndPlay(speaker.SampleStartMs, end);
    }

    [RelayCommand]
    private async Task SaveSpeakerNameAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || !HasLoadedMeeting() || string.IsNullOrWhiteSpace(speaker.DisplayName))
            return;

        await _repository.RenameSpeakerAsync(speaker.SpeakerId, speaker.DisplayName);
        AddLog(AppText.Format("Message126", (speaker.RawLabel), (speaker.DisplayName)));
        if (SelectedMeeting?.Id == meeting?.Id)
            await LoadMeetingDetailAsync(meeting!);
    }

    [RelayCommand]
    private async Task ToggleSpeakerInReportAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || !HasLoadedMeeting())
            return;

        await _repository.SetSpeakerFilteredAsync(speaker.SpeakerId, isFiltered: !speaker.IsFiltered);
        AddLog(speaker.IsFiltered ? AppText.Format("Message127", (speaker.DisplayName)) : AppText.Format("Message128", (speaker.DisplayName)));
        if (SelectedMeeting?.Id == meeting?.Id)
            await LoadMeetingDetailAsync(meeting!);
    }

    [RelayCommand]
    private async Task ToggleSegmentInReportAsync(CaptionDisplayItem? segment)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting() || segment?.CanChangeReportInclusion != true)
            return;

        await _repository.SetSegmentExcludedAsync(meeting.Id, segment.SegmentId, !segment.IsSegmentExcluded);
        if (SelectedMeeting?.Id == meeting.Id)
            await LoadMeetingDetailAsync(meeting);
    }

    [RelayCommand]
    private async Task MergeSpeakerAsync(SpeakerItemViewModel? source)
    {
        var meeting = SelectedMeeting;
        if (source is null || !HasLoadedMeeting())
            return;

        var target = MergeTargetSpeaker;
        if (target is null || target.SpeakerId == source.SpeakerId)
        {
            WarningBanner = AppText.Get("Message129");
            return;
        }

        try
        {
            if (!ConfirmationDialog.Confirm(AppText.Format("Message130", source.DisplayName, target.DisplayName), AppText.Get("Message131"))) return;
            await _repository.MergeSpeakerAsync(source.SpeakerId, target.SpeakerId);
            AddLog(AppText.Format("Message132", (source.DisplayName), (target.DisplayName)));
            if (SelectedMeeting?.Id == meeting?.Id)
                await LoadMeetingDetailAsync(meeting!);
        }
        catch (Exception ex)
        {
            WarningBanner = ex.Message;
        }
    }

    [RelayCommand]
    private void ExportRecordedWav()
    {
        if (SelectedMeeting is null)
            return;

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(SelectedMeeting.AudioTracksJson) ?? new();
        int exported = 0;
        foreach (var t in tracks)
        {
            if (File.Exists(t.PcmPath) && File.Exists(t.MetaPath))
            {
                var wavPath = Path.ChangeExtension(t.PcmPath, ".wav");
                CrashSafePcmWriter.WrapPcmToWav(t.PcmPath, t.MetaPath, wavPath);
                exported++;
            }
        }

        if (exported > 0)
        {
            StatusText = AppText.Format("Message133", (exported));
            AddLog(AppText.Format("Message134", (exported)));
            OpenRecordingsFolder();
        }
        else
        {
            WarningBanner = AppText.Get("Message135");
        }
    }

    [RelayCommand]
    private void ExportMarkdown()
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting())
            return;

        var dlg = new SaveFileDialog
        {
            FileName = $"{SanitizeFileName(meeting.Title)}_rapor.md",
            Filter = AppText.Get("Message136")
        };
        if (dlg.ShowDialog() != true || _loadedMeetingId != meeting.Id)
            return;

        var md = _exporter.BuildMarkdown(meeting, _loadedReport, _loadedSpeakerRecords, _loadedSegments, isReportStale: IsReportStale);
        File.WriteAllText(dlg.FileName, md);
        StatusText = AppText.Format("Message137", (Path.GetFileName(dlg.FileName)));
        AddLog(AppText.Format("Message138", (dlg.FileName)));
    }

    [RelayCommand]
    private void ExportJson()
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting())
            return;

        var dlg = new SaveFileDialog
        {
            FileName = $"{SanitizeFileName(meeting.Title)}_rapor.json",
            Filter = AppText.Get("Message139")
        };
        if (dlg.ShowDialog() != true || _loadedMeetingId != meeting.Id)
            return;

        var json = _exporter.BuildJson(meeting, _loadedReport, _loadedSpeakerRecords, _loadedSegments, isReportStale: IsReportStale);
        File.WriteAllText(dlg.FileName, json);
        StatusText = AppText.Format("Message140", (Path.GetFileName(dlg.FileName)));
        AddLog(AppText.Format("Message141", (dlg.FileName)));
    }

    [RelayCommand]
    private void ToggleFloatingOverlay()
    {
        if (_floatingWindow is null || !_floatingWindow.IsVisible)
        {
            _floatingWindow = new FloatingCaptionWindow { DataContext = this };
            _floatingWindow.Show();
        }
        else
        {
            _floatingWindow.Close();
            _floatingWindow = null;
        }
    }

    private async Task LoadMeetingDetailAsync(MeetingRecord meeting)
    {
        int loadVersion = ++_detailLoadVersion;
        IsDetailLoading = true;
        try
        {
            var (speakers, segments) = await _repository.GetTranscriptAsync(meeting.Id);
            var translations = await _repository.GetTranslationsBySegmentAsync(meeting.Id);
            var reportRec = await _repository.GetLatestReportAsync(meeting.Id);
            if (loadVersion != _detailLoadVersion || HasRecordingSession || SelectedMeeting?.Id != meeting.Id)
                return;

            bool meetingChanged = _loadedMeetingId != meeting.Id;
            if (meetingChanged) TranscriptSpeakerFilter = null;
            _loadedMeetingId = meeting.Id;
            _loadedSpeakerRecords = speakers.ToList();
            _loadedSegments = segments.ToList();

            var targetId = meetingChanged ? null : MergeTargetSpeaker?.SpeakerId;
            ActiveSpeakers.Clear();
            FilteredSpeakers.Clear();
            foreach (var speaker in speakers.Where(s => string.IsNullOrEmpty(s.MergedIntoSpeakerId)))
            {
                var item = new SpeakerItemViewModel(speaker);
                if (speaker.IsFiltered)
                    FilteredSpeakers.Add(item);
                else
                    ActiveSpeakers.Add(item);
            }
            MergeTargetSpeaker = ActiveSpeakers.FirstOrDefault(speaker => speaker.SpeakerId == targetId);
            var filterId = TranscriptSpeakerFilter?.SpeakerId;
            OnPropertyChanged(nameof(TranscriptSpeakers));
            TranscriptSpeakerFilter = TranscriptSpeakers.FirstOrDefault(speaker => speaker.SpeakerId == filterId);

            var spkMap = speakers.ToDictionary(s => s.Id);
            _allLoadedCaptions = segments.Select(segment =>
            {
                var speaker = spkMap.GetValueOrDefault(segment.SpeakerId);
                bool excluded = speaker?.IsFiltered == true || segment.IsExcludedFromReport;
                return new CaptionDisplayItem(
                    segment.Id, segment.StartMs, segment.EndMs, ReportExporter.FormatTimestamp(segment.StartMs),
                    speaker?.DisplayName ?? AppText.Get("Message142"),
                    segment.PrimaryLanguage, segment.EffectiveText, translations.GetValueOrDefault(segment.Id),
                    segment.IsFiller, excluded,
                    excluded ? AppText.Get("Message143") : speaker?.NeedsReview == true ? AppText.Get("Message144") : null,
                    segment.IsExcludedFromReport, CanChangeReportInclusion: !segment.IsFiller && speaker?.IsFiltered != true,
                    SpeakerId: segment.SpeakerId);
            }).ToList();
            ApplyTranscriptFilter();

            if (meetingChanged || !HasPlayableAudio)
                LoadPlayback(ResolvePlayableAudioPath(meeting));
            WarningBanner = meeting.ErrorMessage is null ? null : AppText.TranslateMessage(meeting.ErrorMessage);

            ReportEvidence.Clear();
            _loadedReport = reportRec is null ? null : JsonSerializer.Deserialize<BilingualMeetingReport>(reportRec.ReportJson);
            BuildReportSections();
            if (_loadedReport is null || reportRec is null)
            {
                IsReportStale = false;
                ReportTurkishText = AppText.Get("Message145");
                ReportEnglishText = AppText.Get("Message146");
                return;
            }

            var request = ReportGenerationRequest.FromTranscript(meeting, speakers, segments);
            var currentFp = _validator.ComputeInputFingerprint(request);
            IsReportStale = !string.Equals(currentFp, reportRec.InputFingerprint, StringComparison.Ordinal);
            ReportTurkishText = _exporter.BuildMarkdown(meeting, _loadedReport, speakers, segments,
                ExportLanguageMode.Turkish, includeTranscript: false, isReportStale: IsReportStale);
            ReportEnglishText = _exporter.BuildMarkdown(meeting, _loadedReport, speakers, segments,
                ExportLanguageMode.English, includeTranscript: false, isReportStale: IsReportStale);

            var rows = _allLoadedCaptions.ToDictionary(c => c.SegmentId);
            foreach (var reference in _loadedReport.GetEvidenceItems().SelectMany(item => item.Evidence).Distinct()
                .Where(c => rows.TryGetValue(c.SegmentId, out var row) && row.OriginalText.Contains(c.Quote, StringComparison.Ordinal))
                .OrderBy(c => rows[c.SegmentId].StartMs))
            {
                ReportEvidence.Add(rows[reference.SegmentId] with { OriginalText = reference.Quote });
            }
        }
        catch (Exception ex)
        {
            if (loadVersion == _detailLoadVersion)
            {
                _loadedMeetingId = null;
                WarningBanner = AppText.Format("Message147", (ex.Message));
            }
        }
        finally
        {
            if (loadVersion == _detailLoadVersion) { IsDetailLoading = false; NotifyDetail(); }
        }
    }

    private bool HasLoadedMeeting() =>
        !HasRecordingSession && _loadedMeetingId is not null && _loadedMeetingId == SelectedMeeting?.Id;

    private bool LoadPlayback(string? path)
    {
        if (path is not null && path == _playbackPath && HasPlayableAudio)
            return true;
        try
        {
            _playbackService.Stop();
            HasPlayableAudio = false;
            _playbackPath = null;
            PlaybackTimeText = AppText.Get("Message148");
            if (path is null)
                return false;
            _playbackService.Load(path);
            _playbackPath = path;
            HasPlayableAudio = true;
            return true;
        }
        catch (Exception ex)
        {
            PlaybackTimeText = AppText.Get("Message149");
            WarningBanner = AppText.Format("Message150", (ex.Message));
            return false;
        }
    }

    private static string? ResolvePlayableAudioPath(MeetingRecord meeting, AudioChannelKind? preferredChannel = null)
    {
        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        var preferred = tracks.FirstOrDefault(track => track.Channel == preferredChannel);
        if (preferred is not null)
        {
            if (File.Exists(preferred.PcmPath))
                return preferred.PcmPath;
            if (File.Exists(preferred.EncodedM4aPath))
                return preferred.EncodedM4aPath;
        }
        if (File.Exists(meeting.PlaybackAudioPath))
            return meeting.PlaybackAudioPath;

        foreach (var track in tracks)
        {
            if (File.Exists(track.EncodedM4aPath))
                return track.EncodedM4aPath;
            if (File.Exists(track.PcmPath))
                return track.PcmPath;
        }
        return null;
    }

    private void ApplyTranscriptFilter()
    {
        Captions.Clear();
        var q = TranscriptSearchQuery.Trim();
        var source = _allLoadedCaptions.Where(c => (!HideFillers || !c.IsFiller) && (!HideExcludedSpeech || !c.IsExcluded));
        if (TranscriptSpeakerFilter is { } speakerFilter)
            source = source.Where(c => c.SpeakerId == speakerFilter.SpeakerId);
        if (q.Length > 0)
        {
            source = source.Where(c =>
                c.OriginalText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.SpeakerName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (c.TranslatedText?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        foreach (var item in source)
            Captions.Add(item);
    }

    private void OnLiveAudioChunkAvailable(object? sender, AudioChunk chunk)
    {
        if (LiveTranslationEnabled)
            _ = _liveCoordinator.FeedAudioChunkAsync(chunk);
    }

    private void OnCaptureHealthUpdated(object? sender, CaptureHealthEvent e)
    {
        Dispatch(() =>
        {
            foreach (var ch in e.Channels)
            {
                double pct = Math.Clamp(ch.VuLevel * 320.0, 0, 100);
                string kb = AppText.Format("Message151", (ch.TotalBytesCaptured / 1024.0));

                if (ch.Channel == AudioChannelKind.RemoteLoopback)
                {
                    RemoteVuPercent = pct;
                    RemoteBytesText = kb;
                }
                else
                {
                    LocalVuPercent = pct;
                    LocalBytesText = kb;
                }
            }

            if (!string.IsNullOrWhiteSpace(e.AlertMessage))
                WarningBanner = e.AlertMessage;
        });
    }

    private void OnPlaybackPositionUpdated(object? sender, PlaybackPositionEvent e)
    {
        Dispatch(() =>
        {
            _updatingPlaybackFromTimer = true;
            try
            {
                IsPlayingAudio = e.IsPlaying;
                PlaybackDurationMs = Math.Max(1, e.TotalDurationMs);
                PlaybackPositionMs = e.PositionMs;
                PlaybackTimeText = AppText.Format("Message152", (TimeSpan.FromMilliseconds(e.PositionMs)), (TimeSpan.FromMilliseconds(e.TotalDurationMs)));
            }
            finally
            {
                _updatingPlaybackFromTimer = false;
            }
        });
    }

    private void OnLiveDraftUpdated(object? sender, LiveCaptionDraftEvent e)
    {
        Dispatch(() =>
        {
            DraftSpeaker = AppText.Format("Message153", (e.SpeakerLabel), (e.OriginalLanguage));
            DraftOriginalText = e.DraftOriginalText;
            DraftTranslatedText = e.DraftTranslatedText;
        });
    }

    private void OnLiveFinalCommitted(object? sender, LiveCaptionFinalEvent e)
    {
        Dispatch(() =>
        {
            var ts = TimeSpan.FromMilliseconds(e.StartMs).ToString(@"mm\:ss");
            var item = new CaptionDisplayItem(e.SegmentId, e.StartMs, e.EndMs, ts, e.SpeakerName, e.OriginalLanguage, e.OriginalText, e.TranslatedText);
            _allLoadedCaptions.Add(item);
            Captions.Add(item);
            DraftOriginalText = string.Empty;
            DraftTranslatedText = string.Empty;
        });
    }

    private void OnJobProgressChanged(object? sender, JobProgressEvent e)
    {
        Dispatch(async () =>
        {
            StatusText = AppText.Format("Message154", (PresentationLabels.Status(e.Status)), AppText.TranslateMessage(e.Message));
            ProcessingMessage = AppText.TranslateMessage(e.Message);
            if (e.Status is MeetingStatus.Completed or MeetingStatus.Failed or MeetingStatus.NoSpeech or MeetingStatus.TranscriptReady or MeetingStatus.Recorded)
                _pendingAnalysis.Remove(e.MeetingId);
            AddLog(AppText.Format("Message155", (e.MeetingId[..Math.Min(6, e.MeetingId.Length)]), (e.Status), (e.Message)));
            await RefreshMeetingsAsync();
        });
    }

    private StructuredGlossary BuildGlossary()
    {
        var terms = GlossaryTermsText
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new StructuredGlossary
        {
            Terms = terms,
            LanguageHints = new List<string> { "tr", "en" }
        };
    }

    private async Task RefreshMeetingsAsync()
    {
        int version = ++_meetingRefreshVersion;
        var list = await _repository.ListMeetingsAsync();
        if (version != _meetingRefreshVersion) return;
        var selectedId = SelectedMeeting?.Id;
        Meetings.Clear();
        foreach (var item in list)
            Meetings.Add(item);

        if (selectedId is not null)
            SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == selectedId);
        await RefreshOverviewAsync();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private void AddLog(string message)
    {
        DiagnosticsLog.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        while (DiagnosticsLog.Count > 120)
            DiagnosticsLog.RemoveAt(DiagnosticsLog.Count - 1);
    }

    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }
}
