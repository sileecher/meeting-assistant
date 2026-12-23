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
    string? SpeakerId = null,
    bool IsRedacted = false,
    bool NeedsReview = false)
{
    public string ReportActionLabel => IsSegmentExcluded ? AppText.Get("Message070") : AppText.Get("Message071");
    public string RedactActionLabel => IsRedacted ? AppText.Get("Transcript.Unredact") : AppText.Get("Transcript.Redact");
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
    public string? VoiceProfileId { get; }
    public string? SuggestedProfileName { get; }
    public bool HasVoiceSuggestion => !string.IsNullOrWhiteSpace(SuggestedProfileName) && !string.IsNullOrWhiteSpace(VoiceProfileId);
    public string VoiceSuggestionText => HasVoiceSuggestion
        ? AppText.Format("VoiceProfile.PossibleMatch", SuggestedProfileName!)
        : string.Empty;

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
        VoiceProfileId = record.VoiceProfileId;
        SuggestedProfileName = record.SuggestedProfileName;
        _displayName = record.DisplayName;
    }
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(ChannelLabel));
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(VoiceSuggestionText));
    }
}

public sealed record VoiceProfileItemViewModel(string ProfileId, string DisplayName, bool IsEnabled, int SampleCount)
{
    public string StatusText => IsEnabled
        ? AppText.Format("VoiceProfile.StatusEnabled", SampleCount)
        : AppText.Format("VoiceProfile.StatusDisabled", SampleCount);
}

public sealed record TranscriptVersionItemViewModel(string RunId, int VersionNumber, string Provider, bool IsActive)
{
    public string Label => $"v{VersionNumber} · {Provider}{(IsActive ? " ★" : "")}";
}

public partial class MainViewModel : ObservableObject
{
    private readonly SemaphoreSlim _recordingLifecycle = new(1, 1);
    private CaptureSessionResult? _pendingCaptureResult;

    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ISonioxSecretStore _sonioxSecretStore;
    private readonly SonioxAsyncCoordinator? _sonioxCoordinator;
    private readonly LocalVoiceProfileService? _voiceProfileService;
    private readonly LocalModelManager _models;
    private readonly AppProcessEnumerator _processEnumerator;
    private readonly AudioDeviceWatcher _deviceWatcher;
    private readonly WasapiDualCaptureEngine _captureEngine;
    private readonly AudioPlaybackService _playbackService;
    private readonly JobOrchestrator _jobOrchestrator;
    private readonly IMeetingRepository _repository;
    private readonly MediaFoundationEncoderService _encoder;
    private readonly ReportValidator _validator;
    private readonly ReportExporter _exporter;
    private readonly Dictionary<string, JobProgressEvent> _jobProgressByMeeting = new(StringComparer.Ordinal);

    private FloatingCaptionWindow? _floatingWindow;
    private MeetingRecord? _activeRecordingMeeting;
    private List<CaptionDisplayItem> _allLoadedCaptions = new();
    private BilingualMeetingReport? _loadedReport;
    private MeetingReportRecord? _loadedReportRecord;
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
    public ObservableCollection<VoiceProfileItemViewModel> SavedVoiceProfiles { get; } = new();
    public ObservableCollection<TranscriptVersionItemViewModel> TranscriptVersions { get; } = new();

    public IReadOnlyList<CaptureMode> AvailableCaptureModes { get; } = new[]
    {
        CaptureMode.DualLoopbackAndMic,
        CaptureMode.LoopbackOnly,
        CaptureMode.MicOnly
    };

    [ObservableProperty] private string _osCapabilityBadge = string.Empty;
    [ObservableProperty] private string _apiKeysBadge = string.Empty;
    [ObservableProperty] private AppTargetInfo? _selectedApp;
    public bool IsProcessLoopbackSupported => WasapiDualCaptureEngine.IsProcessLoopbackSupported;
    [ObservableProperty] private CaptureMode _selectedCaptureMode = WasapiDualCaptureEngine.IsProcessLoopbackSupported
        ? CaptureMode.DualLoopbackAndMic
        : CaptureMode.MicOnly;
    [ObservableProperty] private string _meetingTitle = AppText.Format("Message074", (DateTime.Now));
    [ObservableProperty] private string _glossaryTermsText = string.Empty;
    [ObservableProperty] private bool _localMultiSpeaker;
    [ObservableProperty] private bool _liveTranslationEnabled;

    [ObservableProperty] private MeetingRecord? _selectedMeeting;
    [ObservableProperty] private string _transcriptSearchQuery = string.Empty;
    [ObservableProperty] private bool _hideFillers;
    [ObservableProperty] private bool _hideExcludedSpeech;
    [ObservableProperty] private bool _showReviewNeededOnly;
    [ObservableProperty] private bool _hasUndoableEdit;
    [ObservableProperty] private double _processingProgressPercent;
    [ObservableProperty] private bool _isProcessingIndeterminate = true;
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
    [ObservableProperty] private bool _isReportWithheldDueToRedaction;
    [ObservableProperty] private string _reportTurkishText = AppText.Get("Message079");
    [ObservableProperty] private string _reportEnglishText = AppText.Get("Message080");

    // Report submission preview & optional personal data masking
    [ObservableProperty] private bool _isReportPreviewVisible;
    [ObservableProperty] private string _personalMaskTermsText = string.Empty;
    [ObservableProperty] private string _reportPreviewRecipientText = string.Empty;
    [ObservableProperty] private string _reportPreviewBudgetText = string.Empty;
    [ObservableProperty] private string _reportPreviewLinesText = string.Empty;
    private string? _approvedPreviewViewHash;

    // Selectable split point, version rollback, Soniox regroup & offline remote recovery state
    [ObservableProperty] private string _splitTargetWordText = string.Empty;
    [ObservableProperty] private TranscriptVersionItemViewModel? _selectedTranscriptVersion;
    [ObservableProperty] private bool _hasMultipleTranscriptVersions;
    [ObservableProperty] private bool _hasStoredSonioxTokens;
    [ObservableProperty] private bool _hasPendingSonioxJob;
    [ObservableProperty] private bool _canResumePendingSonioxJob;
    [ObservableProperty] private bool _canCleanupPendingSonioxJob;
    [ObservableProperty] private string _pendingSonioxBannerText = string.Empty;
    private RemoteJobRecord? _pendingSonioxJob;

    public bool IsVoiceProfilesEnabled => _settings.EnableLocalVoiceProfiles;
    public bool HasSavedVoiceProfiles => SavedVoiceProfiles.Count > 0;
    public bool CanRegroupSoniox => CanAnalyze && HasStoredSonioxTokens;

    public MainViewModel(
        AppSettings settings,
        ISecretStore secretStore,
        LocalModelManager models,
        AppProcessEnumerator processEnumerator,
        AudioDeviceWatcher deviceWatcher,
        WasapiDualCaptureEngine captureEngine,
        AudioPlaybackService playbackService,
        JobOrchestrator jobOrchestrator,
        IMeetingRepository repository,
        MediaFoundationEncoderService encoder,
        ReportValidator validator,
        ReportExporter exporter,
        ISonioxSecretStore? sonioxSecretStore = null,
        SonioxAsyncCoordinator? sonioxCoordinator = null,
        LocalVoiceProfileService? voiceProfileService = null)
    {
        _settings = settings;
        _secretStore = secretStore;
        _sonioxSecretStore = sonioxSecretStore ?? new DpapiSonioxSecretStore(settings);
        _sonioxCoordinator = sonioxCoordinator;
        _voiceProfileService = voiceProfileService;
        _models = models;
        _processEnumerator = processEnumerator;
        _deviceWatcher = deviceWatcher;
        _captureEngine = captureEngine;
        _playbackService = playbackService;
        _jobOrchestrator = jobOrchestrator;
        _repository = repository;
        _encoder = encoder;
        _validator = validator;
        _exporter = exporter;

        _liveTranslationEnabled = false;

        bool supported = AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs();
        OsCapabilityBadge = supported
            ? $"Win Build {AppProcessEnumerator.CurrentOsBuild} • Process Loopback"
            : $"Win Build {AppProcessEnumerator.CurrentOsBuild} • Sistem Loopback Fallback";

        RefreshApiKeysBadge();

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
    partial void OnShowReviewNeededOnlyChanged(bool value) => ApplyTranscriptFilter();
    partial void OnTranscriptSpeakerFilterChanged(SpeakerItemViewModel? value) => ApplyTranscriptFilter();

    [RelayCommand]
    private void ClearTranscriptSpeakerFilter() => TranscriptSpeakerFilter = null;

    public IEnumerable<SpeakerItemViewModel> TranscriptSpeakers => ActiveSpeakers.Concat(FilteredSpeakers);

    partial void OnSelectedMeetingChanged(MeetingRecord? value)
    {
        if (_loadedMeetingId != value?.Id)
        {
            _allLoadedCaptions.Clear();
            TranscriptRows = [];
            Captions.Clear();
            NameSuggestions.Clear();
            ReportEvidence.Clear();
        }
        SelectedMeetingTitleDraft = value?.Title ?? "";
        OnPropertyChanged(nameof(SelectedMeetingTitle));
        _playbackService.Stop();
        _loadedReport = null;
        _loadedReportRecord = null;
        BuildReportSections();
        RefreshSelectedMeetingProgress(value?.Id);
        NotifyDetail();
        if (value is not null && !HasRecordingSession)
            _ = LoadMeetingDetailAsync(value);
    }

    private void RefreshSelectedMeetingProgress(string? meetingId)
    {
        if (meetingId is not null && _jobProgressByMeeting.TryGetValue(meetingId, out var ev))
        {
            ProcessingMessage = AppText.TranslateMessage(ev.Message);
            IsProcessingIndeterminate = !ev.ProgressPercent.HasValue;
            ProcessingProgressPercent = ev.ProgressPercent ?? 0;
        }
        else
        {
            ProcessingMessage = string.Empty;
            IsProcessingIndeterminate = true;
            ProcessingProgressPercent = 0;
        }
    }

    partial void OnPlaybackPositionMsChanged(double value)
    {
        if (!_updatingPlaybackFromTimer && HasPlayableAudio)
            _playbackService.Seek((long)value);
    }

    public async Task InitializeAsync()
    {
        RefreshApplications();
        await RefreshVoiceProfilesAsync();
        await RefreshMeetingsAsync();
        if (Meetings.Count > 0 && SelectedMeeting is null)
            SelectedMeeting = Meetings[0];
        AddLog(AppText.Format("Message082", (OsCapabilityBadge)));
    }

    private void RefreshApiKeysBadge()
    {
        var s = _secretStore.Load();
        var openai = string.IsNullOrWhiteSpace(s.OpenAiApiKey) ? AppText.Get("Message085") : AppText.Get("Message086");
        var soniox = _sonioxSecretStore.HasSonioxAsyncApiKey()
            ? AppText.Get("Soniox.KeyBadgeConfigured")
            : AppText.Get("Soniox.KeyBadgeMissing");
        ApiKeysBadge = $"{openai} · {soniox}";
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        var dlg = new SettingsWindow(_settings, _secretStore, _deviceWatcher, _models, _repository, _sonioxSecretStore)
        {
            Owner = Application.Current?.MainWindow
        };

        if (dlg.ShowDialog() == true)
        {
            RefreshApiKeysBadge();
            OnPropertyChanged(nameof(ProviderSummary));
            OnPropertyChanged(nameof(IsVoiceProfilesEnabled));
            await RefreshVoiceProfilesAsync();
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
            TranscriptRows = [];
            NameSuggestions.Clear();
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
                bool transcribe = true;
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
            InitialDirectory = _settings.RecordingsDirectory,
            Title = AppText.Get("Message112"),
            Filter = AppText.Get("Message113")
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var id = Guid.NewGuid().ToString("N");
            var dir = Path.Combine(_settings.RecordingsDirectory, id);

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

            bool transcribe = true;
            var meeting = new MeetingRecord
            {
                Id = id,
                Title = Path.GetFileNameWithoutExtension(dialog.FileName),
                CaptureMode = CaptureMode.FileImport,
                PreferredLanguage = _settings.PreferredLanguage,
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
    private void TranscribeLocally()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording) return;
        _jobOrchestrator.EnqueueOperation(new JobRequest(
            MeetingId: SelectedMeeting.Id,
            OperationKind: JobOperationKind.LocalTranscribe,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: false,
            ForceReextract: SelectedMeeting.TranscriptSource == TranscriptSourceMode.AsyncRefined,
            TriggerAction: "user_local_transcribe"));
    }

    [RelayCommand]
    private void RediarizeSpeakersOnly()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording) return;
        _jobOrchestrator.EnqueueOperation(new JobRequest(
            MeetingId: SelectedMeeting.Id,
            OperationKind: JobOperationKind.RediarizeOnly,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: false,
            TriggerAction: "user_rediarize_only"));
    }

    [RelayCommand]
    private void RegroupSonioxTokens()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording) return;
        _jobOrchestrator.EnqueueOperation(new JobRequest(
            MeetingId: SelectedMeeting.Id,
            OperationKind: JobOperationKind.RegroupSonioxTokens,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: false,
            TriggerAction: "user_regroup_soniox"));
    }

    [RelayCommand]
    private async Task ProcessWithSonioxAsync()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording) return;
        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            WarningBanner = AppText.Get("Soniox.OfflineBlocked");
            return;
        }
        if (!_sonioxSecretStore.HasSonioxAsyncApiKey())
        {
            WarningBanner = AppText.Get("Soniox.MissingKey");
            return;
        }

        var meeting = await _repository.GetMeetingAsync(SelectedMeeting.Id);
        if (meeting is null || meeting.Status == MeetingStatus.Live) return;

        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        var inputs = JobOrchestrator.BuildSonioxAudioInputs(tracks, meeting.DurationMs);
        if (inputs.Count == 0)
        {
            WarningBanner = AppText.Get("Message042");
            return;
        }
        if (inputs.Any(t => t.DurationMs > SonioxConsentBuilder.MaxSingleFileDurationMs))
        {
            WarningBanner = AppText.Get("Soniox.DurationLimitExceeded");
            return;
        }

        var glossary = JsonSerializer.Deserialize<StructuredGlossary>(meeting.GlossaryJson) ?? new StructuredGlossary();
        var hints = SonioxConsentBuilder.ResolveLanguageHints(meeting.PreferredLanguage);
        var model = string.IsNullOrWhiteSpace(_settings.SonioxAsyncModel) ? AppSettings.DefaultSonioxAsyncModel : _settings.SonioxAsyncModel;
        var summary = SonioxConsentBuilder.BuildSummary(
            meeting.Id,
            _settings.SonioxAsyncApiBaseUrl,
            model,
            inputs,
            hints,
            glossary.Terms);

        var channelNames = string.Join(", ", summary.Channels.Select(AppText.Channel));
        var promptText = $"{summary.IrreversibleAudioNotice}\n\n"
            + $"• {AppText.Format("Soniox.ConsentMeetingAndChannels", meeting.Title, channelNames)}\n"
            + $"• {summary.RecipientEndpoint} ({summary.Model})\n"
            + $"• {summary.ScopeSummary}\n"
            + $"• {AppText.Get("Local.Language")}: {(summary.LanguageHints.Count == 0 ? AppText.Get("Local.Auto") : string.Join(", ", summary.LanguageHints))}\n"
            + (summary.ContextTerms.Count > 0 ? $"• {string.Join(", ", summary.ContextTerms)}\n" : string.Empty)
            + $"\n{summary.RetentionAndDeletionNotice}";

        if (!ConfirmationDialog.Confirm(promptText, AppText.Get("Soniox.ConsentTitle")))
            return;

        var approval = new SonioxConsentApproval(
            MeetingId: meeting.Id,
            ConsentFingerprint: summary.ConsentFingerprint,
            ApprovedAtUtc: DateTimeOffset.UtcNow,
            Model: summary.Model,
            LanguageHints: summary.LanguageHints,
            ContextTerms: summary.ContextTerms);

        _jobOrchestrator.EnqueueOperation(new JobRequest(
            MeetingId: meeting.Id,
            OperationKind: JobOperationKind.SonioxAsyncTranscribe,
            RunId: Guid.NewGuid().ToString("N"),
            RequestReport: false,
            TriggerAction: "user_soniox_async",
            SonioxOptions: new SonioxAsyncRunOptions(approval)));
    }

    [RelayCommand]
    private void CancelProcessing()
    {
        if (SelectedMeeting is not null) _jobOrchestrator.CancelMeeting(SelectedMeeting.Id);
    }

    partial void OnPersonalMaskTermsTextChanged(string value)
    {
        if (IsReportPreviewVisible && SelectedMeeting is not null)
            TryBuildReportPreview(SelectedMeeting, _loadedSpeakerRecords, _loadedSegments);
    }

    public static IReadOnlyDictionary<string, string>? ParsePersonalMaskingMap(string? rawTerms)
    {
        if (string.IsNullOrWhiteSpace(rawTerms))
            return null;
        var entries = rawTerms
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (entries.Length == 0)
            return null;

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            int eq = entry.IndexOf('=');
            if (eq > 0 && eq + 1 < entry.Length)
                map[entry[..eq].Trim()] = entry[(eq + 1)..].Trim();
            else
                map[entry] = $"[REDACTED_NAME_{i + 1}]";
        }
        return map;
    }

    private bool TryBuildReportPreview(
        MeetingRecord meeting,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments)
    {
        var maskMap = ParsePersonalMaskingMap(PersonalMaskTermsText);
        var req = ReportGenerationRequest.FromTranscript(
            meeting, speakers, segments,
            personalMaskingMap: maskMap,
            useShortSpeakerIds: maskMap is { Count: > 0 });
        if (req.ActiveSegments.Count == 0)
        {
            WarningBanner = AppText.Get("Message049");
            IsReportPreviewVisible = false;
            _approvedPreviewViewHash = null;
            return false;
        }

        var prepared = Core.Analysis.TranscriptPreparation.Prepare(req);
        var opts = _settings.CreateAnalysisProviderOptions();
        var budget = Core.Analysis.TokenBudget.Evaluate(
            OpenAiGpt54MiniProvider.BuildSystemPrompt(),
            prepared.Json,
            OpenAiGpt54MiniProvider.BuildStrictReportJsonSchema().ToJsonString(),
            opts.Budget);
        var cost = opts.Pricing is null
            ? null
            : Core.Analysis.AnalysisCost.Estimate(budget.Input.Tokens, budget.ReservedOutput, opts.Pricing);
        var costText = cost is null ? "—" : $"{cost.Amount:F4} {cost.Currency}";

        int excludedCount = Math.Max(0, segments.Count - req.ActiveSegments.Count);
        int maskCount = maskMap?.Count ?? 0;

        ReportPreviewRecipientText = AppText.Format("Report.PreviewRecipient",
            _settings.OpenAiApiBaseUrl.TrimEnd('/'), _settings.OpenAiReportModel);
        ReportPreviewBudgetText = AppText.Format("Report.PreviewBudget",
            req.ActiveSegments.Count, excludedCount, req.ActiveSpeakers.Count, maskCount, budget.Input.Tokens, costText);

        var spkNames = req.ActiveSpeakers.ToDictionary(s => s.Id,
            s => maskCount > 0 ? Core.Analysis.TranscriptPreparation.ApplyPersonalMasking(s.DisplayName, maskMap) : s.DisplayName);
        var previewLines = req.ActiveSegments
            .OrderBy(s => s.StartMs).ThenBy(s => s.SeqNo).ThenBy(s => s.Id)
            .Select(s =>
            {
                var lineText = prepared.EffectiveTextBySegmentId is not null && prepared.EffectiveTextBySegmentId.TryGetValue(s.Id, out var masked)
                    ? masked
                    : s.EffectiveText;
                var spkLabel = spkNames.GetValueOrDefault(s.SpeakerId, s.SpeakerId);
                return $"[{ReportExporter.FormatTimestamp(s.StartMs)}] {spkLabel}: {lineText}";
            });
        ReportPreviewLinesText = string.Join(Environment.NewLine, previewLines);
        _approvedPreviewViewHash = prepared.ViewHash;
        return true;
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
            if (meeting.TranscriptSource != TranscriptSourceMode.AsyncRefined)
            {
                WarningBanner = AppText.Get("Local.ReviewFirst");
                return;
            }
            var secrets = _secretStore.Load();
            if (meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined && string.IsNullOrWhiteSpace(secrets.OpenAiApiKey))
            {
                WarningBanner = AppText.Get("Message121");
                return;
            }

            var (speakers, segments) = await _repository.GetTranscriptAsync(meeting.Id);
            if (!TryBuildReportPreview(meeting, speakers, segments))
                return;

            IsReportPreviewVisible = true;
            DetailTabIndex = 2;
        }
        catch (Exception ex)
        {
            WarningBanner = AppText.Format("Message124", (ex.Message));
            AddLog(AppText.Format("Message125", (ex.Message)));
        }
    }

    [RelayCommand]
    private void CancelReportPreview()
    {
        IsReportPreviewVisible = false;
        _approvedPreviewViewHash = null;
    }

    [RelayCommand]
    private async Task ConfirmAndSendReportAsync()
    {
        if (!CanAnalyze || SelectedMeeting is null || IsRecording || !IsReportPreviewVisible)
            return;

        try
        {
            var meeting = await _repository.GetMeetingAsync(SelectedMeeting.Id);
            if (meeting is null || meeting.Status == MeetingStatus.Live)
                return;
            var secrets = _secretStore.Load();
            if (string.IsNullOrWhiteSpace(secrets.OpenAiApiKey))
            {
                WarningBanner = AppText.Get("Message121");
                return;
            }

            var (speakers, segments) = await _repository.GetTranscriptAsync(meeting.Id);
            var maskMap = ParsePersonalMaskingMap(PersonalMaskTermsText);
            var req = ReportGenerationRequest.FromTranscript(
                meeting, speakers, segments,
                personalMaskingMap: maskMap,
                useShortSpeakerIds: maskMap is { Count: > 0 });
            if (req.ActiveSegments.Count == 0)
            {
                WarningBanner = AppText.Get("Message049");
                return;
            }
            var currentPrepared = Core.Analysis.TranscriptPreparation.Prepare(req);
            if (!string.Equals(currentPrepared.ViewHash, _approvedPreviewViewHash, StringComparison.Ordinal))
            {
                // Content or masking changed after preview opened: show refreshed preview before allowing submission!
                TryBuildReportPreview(meeting, speakers, segments);
                WarningBanner = AppText.Get("Report.PreviewChangedError");
                return;
            }

            IsReportPreviewVisible = false;
            _pendingAnalysis.Add(meeting.Id);
            NotifyDetail();
            bool queued = _jobOrchestrator.EnqueueOperation(new JobRequest(
                MeetingId: meeting.Id,
                OperationKind: JobOperationKind.GenerateReport,
                RunId: Guid.NewGuid().ToString("N"),
                RequestReport: true,
                TriggerAction: "user_confirmed_report_preview",
                PersonalMaskingMap: maskMap,
                ExpectedPreparedViewHash: currentPrepared.ViewHash));
            StatusText = queued ? AppText.Get("Message122") : AppText.Get("Message123");
            if (!queued)
            {
                _pendingAnalysis.Remove(meeting.Id);
                NotifyDetail();
            }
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
    private async Task ResumePendingSonioxJobAsync()
    {
        if (!CanAnalyze || SelectedMeeting is null || _pendingSonioxJob is null || _sonioxCoordinator is null)
            return;
        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            WarningBanner = AppText.Get("Soniox.OfflineBlocked");
            return;
        }
        if (!_sonioxSecretStore.HasSonioxAsyncApiKey())
        {
            WarningBanner = AppText.Get("Soniox.MissingKey");
            return;
        }

        var meeting = await _repository.GetMeetingAsync(SelectedMeeting.Id);
        if (meeting is null) return;
        var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
        var inputs = JobOrchestrator.BuildSonioxAudioInputs(tracks, meeting.DurationMs);
        if (inputs.Count == 0)
        {
            WarningBanner = AppText.Get("Message042");
            return;
        }

        var glossary = JsonSerializer.Deserialize<StructuredGlossary>(meeting.GlossaryJson) ?? new StructuredGlossary();
        var hints = JsonSerializer.Deserialize<List<string>>(_pendingSonioxJob.LanguageHintsJson)
            ?? SonioxConsentBuilder.ResolveLanguageHints(meeting.PreferredLanguage).ToList();
        var summary = SonioxConsentBuilder.BuildSummary(
            meeting.Id, _settings.SonioxAsyncApiBaseUrl, _pendingSonioxJob.ModelVersion, inputs, hints, glossary.Terms);

        bool allowDuplicateRetry = false;
        if (_pendingSonioxJob.State is RemoteJobState.AmbiguousUpload or RemoteJobState.AmbiguousCreate
            or RemoteJobState.UploadPending or RemoteJobState.CreatePending)
        {
            if (!ConfirmationDialog.Confirm(AppText.Get("Soniox.AmbiguousRequiresDecision"), AppText.Get("Soniox.ConsentTitle")))
                return;
            allowDuplicateRetry = true;
        }

        var approval = new SonioxConsentApproval(
            MeetingId: meeting.Id,
            ConsentFingerprint: summary.ConsentFingerprint,
            ApprovedAtUtc: DateTimeOffset.UtcNow,
            Model: _pendingSonioxJob.ModelVersion,
            LanguageHints: hints,
            ContextTerms: glossary.Terms,
            AllowDuplicateChargeRetry: allowDuplicateRetry);

        _jobOrchestrator.EnqueueOperation(new JobRequest(
            MeetingId: meeting.Id,
            OperationKind: JobOperationKind.ResumeJob,
            RunId: _pendingSonioxJob.RunId,
            RequestReport: false,
            TriggerAction: "user_resume_soniox",
            SonioxOptions: new SonioxAsyncRunOptions(approval, RunId: _pendingSonioxJob.RunId),
            ResumeRemoteJobId: _pendingSonioxJob.Id));
    }

    [RelayCommand]
    private async Task CleanupPendingSonioxJobsAsync()
    {
        if (SelectedMeeting is null || _sonioxCoordinator is null)
            return;
        if (SonioxAsyncClient.IsOfflineBlocked())
        {
            WarningBanner = AppText.Get("Soniox.OfflineBlocked");
            return;
        }

        var jobs = await _repository.GetRemoteJobsForMeetingAsync(SelectedMeeting.Id);
        SonioxCleanupOutcome? latest = null;
        foreach (var j in jobs.Where(j => !j.TranscriptionDeleted || !j.FileDeleted))
            latest = await _sonioxCoordinator.CleanupRemoteJobAsync(j.Id);

        if (latest is not null)
        {
            StatusText = AppText.Format("Soniox.CleanupResultStatus",
                latest.CleanupState, latest.TranscriptionDeleted, latest.FileDeleted);
        }
        await LoadMeetingDetailAsync(SelectedMeeting);
    }

    [RelayCommand]
    private async Task RestoreSelectedTranscriptVersionAsync()
    {
        var meeting = SelectedMeeting;
        var target = SelectedTranscriptVersion;
        if (meeting is null || target is null || !HasLoadedMeeting() || target.IsActive)
            return;

        if (await _repository.RollbackToTranscriptRunAsync(meeting.Id, target.RunId))
        {
            var refreshed = await _repository.GetMeetingAsync(meeting.Id) ?? meeting;
            StatusText = AppText.Format("Transcript.VersionRestored", target.Label);
            await LoadMeetingDetailAsync(refreshed);
        }
    }

    private async Task RefreshVoiceProfilesAsync()
    {
        SavedVoiceProfiles.Clear();
        if (_voiceProfileService is not null)
        {
            var profiles = await _voiceProfileService.ListProfilesAsync();
            foreach (var p in profiles)
                SavedVoiceProfiles.Add(new VoiceProfileItemViewModel(p.Id, p.DisplayName, p.IsEnabled, p.SampleCount));
        }
        OnPropertyChanged(nameof(HasSavedVoiceProfiles));
        OnPropertyChanged(nameof(IsVoiceProfilesEnabled));
    }

    [RelayCommand]
    private async Task EnrollSpeakerVoiceProfileAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || meeting is null || !HasLoadedMeeting() || _voiceProfileService is null)
            return;
        if (!_settings.EnableLocalVoiceProfiles)
        {
            WarningBanner = AppText.Get("VoiceProfile.Disabled");
            return;
        }
        if (!_voiceProfileService.IsSupported)
        {
            WarningBanner = AppText.Get("VoiceProfile.ModelNotReady");
            return;
        }
        if (string.IsNullOrWhiteSpace(speaker.DisplayName))
        {
            WarningBanner = AppText.Get("Local.SpeakerName");
            return;
        }
        if (!ConfirmationDialog.Confirm(
            AppText.Format("VoiceProfile.EnrollConsentPrompt", speaker.DisplayName.Trim()),
            AppText.Get("VoiceProfile.SectionHeading")))
        {
            return;
        }

        try
        {
            var tracks = JsonSerializer.Deserialize<List<RecordedTrackMetadata>>(meeting.AudioTracksJson) ?? new();
            var track = tracks.FirstOrDefault(t => t.Channel == speaker.SourceChannel) ?? tracks.FirstOrDefault();
            var audioPath = track is null ? ResolvePlayableAudioPath(meeting, speaker.SourceChannel)
                : (File.Exists(track.PcmPath) ? track.PcmPath : track.EncodedM4aPath);
            if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
            {
                WarningBanner = AppText.Get("Message042");
                return;
            }

            var samples = await Task.Run(() => AudioSliceReader.ReadMono16kFloatSamples(audioPath));
            var speakerSegments = _loadedSegments
                .Where(s => s.SpeakerId == speaker.SpeakerId && !s.IsFiller && !s.IsRedacted)
                .OrderByDescending(s => s.EndMs - s.StartMs)
                .Take(5)
                .Select(s => new VoiceSampleSlice(s, AudioSliceReader.ExtractSlice(samples, s.StartMs, s.EndMs)))
                .ToList();

            var profile = await _voiceProfileService.EnrollProfileAsync(
                speaker.DisplayName.Trim(), participantConsent: true, speakerSegments);
            await RefreshVoiceProfilesAsync();
            StatusText = AppText.Format("VoiceProfile.EnrolledSuccess", profile.DisplayName, profile.SampleCount);
        }
        catch (Exception ex)
        {
            WarningBanner = ex.Message;
        }
    }

    [RelayCommand]
    private async Task AcceptVoiceSuggestionAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || meeting is null || !HasLoadedMeeting() || !speaker.HasVoiceSuggestion)
            return;
        await _repository.AcceptSpeakerProfileSuggestionAsync(
            meeting.Id, speaker.SpeakerId, speaker.VoiceProfileId!, speaker.SuggestedProfileName!);
        await LoadMeetingDetailAsync(meeting);
    }

    [RelayCommand]
    private async Task RejectVoiceSuggestionAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || meeting is null || !HasLoadedMeeting())
            return;
        await _repository.RejectSpeakerProfileSuggestionAsync(meeting.Id, speaker.SpeakerId);
        await LoadMeetingDetailAsync(meeting);
    }

    [RelayCommand]
    private async Task MarkSpeakerUnknownAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || meeting is null || !HasLoadedMeeting())
            return;
        await _repository.RejectSpeakerProfileSuggestionAsync(meeting.Id, speaker.SpeakerId);
        await _repository.RenameSpeakerAsync(speaker.SpeakerId, AppText.Get("Review.UnknownSpeaker"));
        await LoadMeetingDetailAsync(meeting);
    }

    [RelayCommand]
    private async Task ToggleVoiceProfileEnabledAsync(VoiceProfileItemViewModel? item)
    {
        if (item is null || _voiceProfileService is null)
            return;
        await _voiceProfileService.SetProfileEnabledAsync(item.ProfileId, !item.IsEnabled);
        await RefreshVoiceProfilesAsync();
    }

    [RelayCommand]
    private async Task DeleteVoiceProfileAsync(VoiceProfileItemViewModel? item)
    {
        if (item is null || _voiceProfileService is null)
            return;
        await _voiceProfileService.DeleteProfileAsync(item.ProfileId);
        await RefreshVoiceProfilesAsync();
        if (SelectedMeeting is not null && HasLoadedMeeting())
            await LoadMeetingDetailAsync(SelectedMeeting);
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

    [ObservableProperty] private string _manualSpeakerName = "";
    [ObservableProperty] private SpeakerItemViewModel? _selectedManualSpeaker;

    partial void OnSelectedManualSpeakerChanged(SpeakerItemViewModel? value)
    {
        if (value is not null && !string.IsNullOrWhiteSpace(value.DisplayName))
            ManualSpeakerName = value.DisplayName;
    }

    [RelayCommand]
    private async Task AssignSegmentSpeakerAsync(CaptionDisplayItem? segment)
    {
        if (segment is null || SelectedMeeting is null || !HasLoadedMeeting()) return;
        if (string.IsNullOrWhiteSpace(ManualSpeakerName))
        {
            WarningBanner = AppText.Get("Local.SpeakerName");
            return;
        }
        try
        {
            await _repository.AssignSegmentSpeakerAsync(SelectedMeeting.Id, segment.SegmentId, ManualSpeakerName);
            await LoadMeetingDetailAsync(SelectedMeeting);
        }
        catch (Exception ex) { WarningBanner = ex.Message; }
    }

    [RelayCommand]
    private async Task SaveSpeakerNameAsync(SpeakerItemViewModel? speaker)
    {
        var meeting = SelectedMeeting;
        if (speaker is null || !HasLoadedMeeting())
            return;
        if (string.IsNullOrWhiteSpace(speaker.DisplayName) || speaker.DisplayName.Trim().Length > 120)
        {
            WarningBanner = AppText.Get("Local.SpeakerName");
            return;
        }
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

    public static (int SplitTextIndex, long? SplitTimeMs) ResolveSplitPosition(
        string text, long startMs, long endMs, string? targetWordOrPhrase, double playbackPositionMs)
    {
        if (!string.IsNullOrWhiteSpace(targetWordOrPhrase))
        {
            var needle = targetWordOrPhrase.Trim();
            int found = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (found > 0)
            {
                int spaceBefore = text.LastIndexOf(' ', found);
                int idx = spaceBefore > 0 ? spaceBefore : found;
                return (idx, null);
            }
            if (found == 0 && needle.Length < text.Length)
            {
                int spaceAfter = text.IndexOf(' ', needle.Length);
                if (spaceAfter > 0)
                    return (spaceAfter, null);
            }
        }

        long durMs = endMs - startMs;
        if (durMs > 400 && playbackPositionMs > startMs + 150 && playbackPositionMs < endMs - 150)
        {
            double ratio = (playbackPositionMs - startMs) / (double)durMs;
            int targetChar = Math.Clamp((int)Math.Round(text.Length * ratio), 1, text.Length - 1);
            int right = text.IndexOf(' ', targetChar);
            int left = text.LastIndexOf(' ', targetChar);
            int snapped = right > 0 && (left <= 0 || (right - targetChar) <= (targetChar - left))
                ? right
                : left > 0 ? left : targetChar;
            return (snapped, (long)Math.Round(playbackPositionMs));
        }

        int mid = text.Length / 2;
        for (int radius = 0; radius < text.Length / 3; radius++)
        {
            foreach (int pos in new[] { mid + radius, mid - radius })
            {
                if (pos > 1 && pos < text.Length - 2 && text[pos - 1] is '.' or '?' or '!' && text[pos] == ' ')
                    return (pos, null);
            }
        }

        int spaceRight = text.IndexOf(' ', mid);
        int spaceLeft = text.LastIndexOf(' ', mid);
        int splitIdx = spaceRight > 0 && (spaceLeft < 0 || (spaceRight - mid) <= (mid - spaceLeft))
            ? spaceRight
            : spaceLeft > 0 ? spaceLeft : mid;
        return (splitIdx, null);
    }

    [RelayCommand]
    private async Task SplitSegmentAsync(CaptionDisplayItem? segment)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting() || segment is null)
            return;

        var text = segment.OriginalText;
        if (string.IsNullOrWhiteSpace(text) || text.Length < 4 || segment.IsRedacted)
            return;

        var (splitIdx, splitTimeMs) = ResolveSplitPosition(
            text, segment.StartMs, segment.EndMs, SplitTargetWordText, PlaybackPositionMs);

        try
        {
            await _repository.SplitSegmentAsync(meeting.Id, segment.SegmentId, splitIdx, splitTimeMs);
            if (SelectedMeeting?.Id == meeting.Id)
                await LoadMeetingDetailAsync(meeting);
        }
        catch (Exception ex) { WarningBanner = ex.Message; }
    }

    [RelayCommand]
    private async Task MergeWithNextSegmentAsync(CaptionDisplayItem? segment)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting() || segment is null)
            return;

        int idx = _loadedSegments.FindIndex(s => s.Id == segment.SegmentId);
        if (idx < 0 || idx + 1 >= _loadedSegments.Count)
            return;

        try
        {
            await _repository.MergeSegmentsAsync(meeting.Id, segment.SegmentId, _loadedSegments[idx + 1].Id);
            if (SelectedMeeting?.Id == meeting.Id)
                await LoadMeetingDetailAsync(meeting);
        }
        catch (Exception ex) { WarningBanner = ex.Message; }
    }

    [RelayCommand]
    private async Task ToggleSegmentRedactedAsync(CaptionDisplayItem? segment)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting() || segment is null)
            return;

        try
        {
            await _repository.SetSegmentRedactedAsync(meeting.Id, segment.SegmentId, !segment.IsRedacted);
            if (SelectedMeeting?.Id == meeting.Id)
                await LoadMeetingDetailAsync(meeting);
        }
        catch (Exception ex) { WarningBanner = ex.Message; }
    }

    [RelayCommand]
    private async Task UndoLastEditAsync()
    {
        var meeting = SelectedMeeting;
        if (meeting is null || !HasLoadedMeeting())
            return;

        if (await _repository.UndoLastTranscriptEditAsync(meeting.Id) && SelectedMeeting?.Id == meeting.Id)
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
        int eligible = 0;
        foreach (var t in tracks)
        {
            if (File.Exists(t.PcmPath) && File.Exists(t.MetaPath))
            {
                eligible++;
                var dialog = new SaveFileDialog
                {
                    InitialDirectory = _settings.RecordingsDirectory,
                    FileName = $"{SanitizeFileName(SelectedMeeting.Title)}_{t.Channel}.wav",
                    Filter = "WAV (*.wav)|*.wav"
                };
                if (dialog.ShowDialog() != true) continue;
                CrashSafePcmWriter.WrapPcmToWav(t.PcmPath, t.MetaPath, dialog.FileName);
                exported++;
            }
        }

        if (exported > 0)
        {
            StatusText = AppText.Format("Message133", (exported));
            AddLog(AppText.Format("Message134", (exported)));
        }
        else if (eligible == 0)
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
            InitialDirectory = _settings.RecordingsDirectory,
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
            InitialDirectory = _settings.RecordingsDirectory,
            FileName = ReportExporter.BuildSafeFileName(meeting.Title, meeting.MeetingDate, "json"),
            Filter = AppText.Get("Message139")
        };
        if (dlg.ShowDialog() != true || _loadedMeetingId != meeting.Id)
            return;

        var json = _exporter.BuildJson(meeting, _loadedReport, _loadedSpeakerRecords, _loadedSegments,
            isReportStale: IsReportStale, reportMetadata: _loadedReportRecord);
        File.WriteAllText(dlg.FileName, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StatusText = AppText.Format("Message140", (Path.GetFileName(dlg.FileName)));
        AddLog(AppText.Format("Message141", (dlg.FileName)));
    }

    [RelayCommand]
    private async Task RenameSelectedMeetingAsync(string? newTitle)
    {
        var meeting = SelectedMeeting;
        if (meeting is null || string.IsNullOrWhiteSpace(newTitle))
            return;
        var trimmed = newTitle.Trim();
        if (trimmed.Length > 200) trimmed = trimmed[..200];
        await _repository.RenameMeetingAsync(meeting.Id, trimmed);
        meeting.Title = trimmed;
        SelectedMeetingTitleDraft = trimmed;
        OnPropertyChanged(nameof(SelectedMeetingTitle));
        HistoryView.Refresh();
    }

    [RelayCommand]
    private async Task DeleteSelectedMeetingAsync()
    {
        var meeting = SelectedMeeting;
        if (meeting is null || IsRecording)
            return;
        if (!ConfirmationDialog.Confirm(AppText.Format("Meeting.DeleteConfirm", meeting.Title), AppText.Get("Meeting.Delete")))
            return;
        _playbackService.Stop();
        await _repository.DeleteMeetingAsync(meeting.Id, deleteRecordingDirectory: true);
        Meetings.Remove(meeting);
        SelectedMeeting = null;
        Navigate("History");
        StatusText = AppText.Format("Meeting.Deleted", meeting.Title);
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
            var runs = await _repository.GetTranscriptRunsAsync(meeting.Id);
            var remoteJobs = await _repository.GetRemoteJobsForMeetingAsync(meeting.Id);
            var latestSonioxCache = await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, AudioChannelKind.Single, "soniox_async")
                ?? await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, AudioChannelKind.RemoteLoopback, "soniox_async")
                ?? await _repository.GetLatestRawTrackTranscriptCacheAsync(meeting.Id, AudioChannelKind.LocalMic, "soniox_async");
            if (loadVersion != _detailLoadVersion || HasRecordingSession || SelectedMeeting?.Id != meeting.Id)
                return;

            bool meetingChanged = _loadedMeetingId != meeting.Id;
            if (meetingChanged)
            {
                TranscriptSpeakerFilter = null;
                TranscriptSearchQuery = "";
                HideFillers = HideExcludedSpeech = ShowReviewNeededOnly = false;
                IsReportPreviewVisible = false;
                _approvedPreviewViewHash = null;
            }
            _loadedMeetingId = meeting.Id;
            _loadedSpeakerRecords = speakers.ToList();
            _loadedSegments = segments.ToList();

            // Populate transcript version history
            TranscriptVersions.Clear();
            foreach (var r in runs.Where(r => r.Status is "Promoted" or "Completed" || r.IsActive))
                TranscriptVersions.Add(new TranscriptVersionItemViewModel(r.RunId, r.VersionNumber, r.Provider, r.IsActive || r.RunId == meeting.ActiveTranscriptRunId));
            HasMultipleTranscriptVersions = TranscriptVersions.Count > 1;
            SelectedTranscriptVersion = TranscriptVersions.FirstOrDefault(v => v.IsActive) ?? TranscriptVersions.FirstOrDefault();

            // Populate offline Soniox regroup & recovery / cleanup state (ZERO network calls on load!)
            HasStoredSonioxTokens = latestSonioxCache is not null;
            OnPropertyChanged(nameof(CanRegroupSoniox));
            var actionableJob = remoteJobs.FirstOrDefault(j =>
                j.State != RemoteJobState.TranscriptSaved ||
                j.CleanupState is RemoteCleanupState.Pending or RemoteCleanupState.Failed or RemoteCleanupState.SkippedOffline ||
                (!string.IsNullOrWhiteSpace(j.RemoteFileId) && !j.FileDeleted) ||
                (!string.IsNullOrWhiteSpace(j.RemoteTranscriptionId) && !j.TranscriptionDeleted));
            _pendingSonioxJob = actionableJob;
            HasPendingSonioxJob = actionableJob is not null;
            CanResumePendingSonioxJob = actionableJob is not null && actionableJob.State != RemoteJobState.TranscriptSaved;
            CanCleanupPendingSonioxJob = actionableJob is not null &&
                ((!string.IsNullOrWhiteSpace(actionableJob.RemoteFileId) && !actionableJob.FileDeleted) ||
                 (!string.IsNullOrWhiteSpace(actionableJob.RemoteTranscriptionId) && !actionableJob.TranscriptionDeleted));
            PendingSonioxBannerText = actionableJob is null
                ? string.Empty
                : AppText.Format("Soniox.PendingBanner",
                    actionableJob.State, actionableJob.CleanupState, actionableJob.TranscriptionDeleted, actionableJob.FileDeleted);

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
            HasUndoableEdit = await _repository.HasUndoableTranscriptEditAsync(meeting.Id);
            _allLoadedCaptions = segments.Select(segment =>
            {
                var speaker = spkMap.GetValueOrDefault(segment.SpeakerId);
                bool excluded = speaker?.IsFiltered == true || segment.IsExcludedFromReport;
                var reasons = segment.GetReviewReasons();
                bool needsReview = reasons.Count > 0 || speaker?.NeedsReview == true;
                string? reviewLabel = excluded
                    ? AppText.Get("Message143")
                    : reasons.Count > 0
                        ? string.Join(" · ", reasons.Select(FormatReviewReason))
                        : speaker?.NeedsReview == true
                            ? AppText.Get("Message144")
                            : null;
                return new CaptionDisplayItem(
                    segment.Id, segment.StartMs, segment.EndMs, ReportExporter.FormatTimestamp(segment.StartMs),
                    speaker?.DisplayName ?? AppText.Get("Message142"),
                    segment.PrimaryLanguage, segment.EffectiveText, segment.IsRedacted ? null : translations.GetValueOrDefault(segment.Id),
                    segment.IsFiller, excluded,
                    reviewLabel,
                    segment.IsExcludedFromReport, CanChangeReportInclusion: !segment.IsFiller && speaker?.IsFiltered != true,
                    SpeakerId: segment.SpeakerId,
                    IsRedacted: segment.IsRedacted,
                    NeedsReview: needsReview);
            }).ToList();
            ApplyTranscriptFilter();

            if (meetingChanged || !HasPlayableAudio)
                LoadPlayback(ResolvePlayableAudioPath(meeting));
            WarningBanner = meeting.ErrorMessage is null ? null : AppText.TranslateMessage(meeting.ErrorMessage);

            ReportEvidence.Clear();
            NameSuggestions.Clear();
            _loadedReportRecord = reportRec;
            _loadedReport = reportRec is null ? null : JsonSerializer.Deserialize<BilingualMeetingReport>(reportRec.ReportJson);
            if (_loadedReport is null || reportRec is null)
            {
                IsReportStale = false;
                IsReportWithheldDueToRedaction = false;
                BuildReportSections();
                ReportTurkishText = AppText.Get("Message145");
                ReportEnglishText = AppText.Get("Message146");
                return;
            }

            var request = ReportGenerationRequest.FromTranscript(meeting, speakers, segments);
            var currentFp = _validator.ComputeInputFingerprint(request);
            bool staleByIdentity = false;
            if (!string.IsNullOrWhiteSpace(reportRec.AnalysisIdentity) && request.ActiveSegments.Count > 0)
            {
                try
                {
                    var prepared = Core.Analysis.TranscriptPreparation.Prepare(request);
                    var providerOpts = _settings.CreateAnalysisProviderOptions();
                    var effort = string.IsNullOrWhiteSpace(_settings.OpenAiReasoningEffort) ? "none" : _settings.OpenAiReasoningEffort.Trim();
                    var cfg = new Core.Analysis.AnalysisConfiguration(
                        _settings.OpenAiReportModel, _settings.OpenAiApiBaseUrl.TrimEnd('/'),
                        Core.Analysis.ReportPrompt.Version, Core.Analysis.ReportPrompt.SchemaVersion,
                        ["tr", "en"], providerOpts.Budget.OutputLimit, new Dictionary<string, string> { ["reasoning_effort"] = effort });
                    var excludedIds = segments.Where(s => s.IsExcludedFromReport || s.IsRedacted).Select(s => s.Id).ToArray();
                    var currentIdentity = Core.Analysis.AnalysisIdentity.Compute(prepared, cfg, excludedIds,
                        OpenAiGpt54MiniProvider.BuildSystemPrompt(), OpenAiGpt54MiniProvider.BuildStrictReportJsonSchema().ToJsonString());
                    staleByIdentity = !string.Equals(currentIdentity, reportRec.AnalysisIdentity, StringComparison.Ordinal);
                }
                catch { }
            }
            IsReportStale = staleByIdentity || !string.Equals(currentFp, reportRec.InputFingerprint, StringComparison.Ordinal);
            IsReportWithheldDueToRedaction = ReportExporter.ShouldWithholdStaleReportForPrivacy(_loadedReport, segments, IsReportStale);
            if (!IsReportStale && !_loadedReport.WasMasked)
                LoadNameSuggestions(_loadedReport);
            BuildReportSections();

            if (IsReportPreviewVisible)
                TryBuildReportPreview(meeting, speakers, segments);

            ReportTurkishText = _exporter.BuildMarkdown(meeting, _loadedReport, speakers, segments,
                ExportLanguageMode.Turkish, includeTranscript: false, isReportStale: IsReportStale);
            ReportEnglishText = _exporter.BuildMarkdown(meeting, _loadedReport, speakers, segments,
                ExportLanguageMode.English, includeTranscript: false, isReportStale: IsReportStale);

            if (!IsReportWithheldDueToRedaction)
            {
                var rows = _allLoadedCaptions.ToDictionary(c => c.SegmentId);
                foreach (var reference in _loadedReport.GetAllCitations().Distinct()
                    .Where(c => rows.TryGetValue(c.SegmentId, out var row) && !row.IsRedacted && (_loadedReport.WasMasked || row.OriginalText.Contains(c.Quote, StringComparison.Ordinal)))
                    .OrderBy(c => rows[c.SegmentId].StartMs))
                {
                    ReportEvidence.Add(rows[reference.SegmentId] with { OriginalText = reference.Quote });
                }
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

    private static string FormatReviewReason(SegmentReviewReason reason) => reason switch
    {
        SegmentReviewReason.UnknownSpeaker => AppText.Get("Review.UnknownSpeaker"),
        SegmentReviewReason.PossibleSpeakerChange => AppText.Get("Review.PossibleSpeakerChange"),
        SegmentReviewReason.OverlappingSpeech => AppText.Get("Review.OverlappingSpeech"),
        SegmentReviewReason.NonSpeech => AppText.Get("Review.NonSpeech"),
        SegmentReviewReason.BackgroundCandidate => AppText.Get("Review.BackgroundCandidate"),
        SegmentReviewReason.ApproximateTiming => AppText.Get("Review.ApproximateTiming"),
        _ => AppText.Get("Message144")
    };

    private void ApplyTranscriptFilter()
    {
        Captions.Clear();
        var q = TranscriptSearchQuery.Trim();
        var source = _allLoadedCaptions.Where(c =>
            (!HideFillers || !c.IsFiller)
            && (!HideExcludedSpeech || !c.IsExcluded)
            && (!ShowReviewNeededOnly || c.NeedsReview));
        if (TranscriptSpeakerFilter is { } speakerFilter)
            source = source.Where(c => c.SpeakerId == speakerFilter.SpeakerId);
        // Search keeps the reading view intact. Captions remains the matching subset.
        var context = source.ToArray();
        if (!TranscriptRows.SequenceEqual(context)) TranscriptRows = context;
        source = context;
        if (q.Length > 0)
        {
            source = source.Where(c =>
                (!c.IsRedacted && c.OriginalText.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                c.SpeakerName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!c.IsRedacted && (c.TranslatedText?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)));
        }

        foreach (var item in source)
            Captions.Add(item);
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

    private void OnJobProgressChanged(object? sender, JobProgressEvent e)
    {
        Dispatch(async () =>
        {
            _jobProgressByMeeting[e.MeetingId] = e;
            bool isSelectedMeeting = SelectedMeeting is null || string.Equals(SelectedMeeting.Id, e.MeetingId, StringComparison.Ordinal);
            if (isSelectedMeeting)
            {
                StatusText = AppText.Format("Message154", PresentationLabels.Status(e.Status), AppText.TranslateMessage(e.Message));
                ProcessingMessage = AppText.TranslateMessage(e.Message);
                IsProcessingIndeterminate = !e.ProgressPercent.HasValue;
                ProcessingProgressPercent = e.ProgressPercent ?? 0;
            }
            if (e.Status is MeetingStatus.Completed or MeetingStatus.Failed or MeetingStatus.NoSpeech or MeetingStatus.TranscriptReady or MeetingStatus.Recorded)
                _pendingAnalysis.Remove(e.MeetingId);
            AddLog(AppText.Format("Message155", e.MeetingId[..Math.Min(6, e.MeetingId.Length)], e.Status, e.Message));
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
