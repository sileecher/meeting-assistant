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
    bool CanChangeReportInclusion = false)
{
    public string ReportActionLabel => IsSegmentExcluded ? "Rapora al" : "Rapor dışı";
}

public partial class SpeakerItemViewModel : ObservableObject
{
    public string SpeakerId { get; }
    public string RawLabel { get; }
    public string ChannelLabel { get; }
    public string StatsText { get; }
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
        ChannelLabel = record.SourceChannel == AudioChannelKind.LocalMic ? "Mikrofon" : "Uygulama";
        StatsText = $"{TimeSpan.FromMilliseconds(record.TotalDurationMs):mm\\:ss} • {record.SegmentCount} satır" +
            (record.NeedsReview ? " · İnceleme gerekli" : string.Empty);
        SampleStartMs = record.SampleStartMs;
        SampleEndMs = record.SampleEndMs;
        IsFiltered = record.IsFiltered;
        _displayName = record.DisplayName;
    }
}

public partial class MainViewModel : ObservableObject
{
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
    [ObservableProperty] private string _meetingTitle = $"Toplantı {DateTime.Now:yyyy-MM-dd HH:mm}";
    [ObservableProperty] private string _glossaryTermsText = string.Empty;
    [ObservableProperty] private bool _localMultiSpeaker;
    [ObservableProperty] private bool _liveTranslationEnabled;

    [ObservableProperty] private MeetingRecord? _selectedMeeting;
    [ObservableProperty] private string _transcriptSearchQuery = string.Empty;
    [ObservableProperty] private bool _hideFillers;
    [ObservableProperty] private bool _hideExcludedSpeech;
    [ObservableProperty] private SpeakerItemViewModel? _mergeTargetSpeaker;

    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _statusText = "Hazır";
    [ObservableProperty] private string? _warningBanner;
    [ObservableProperty] private double _remoteVuPercent;
    [ObservableProperty] private double _localVuPercent;
    [ObservableProperty] private string _remoteBytesText = "0 KB";
    [ObservableProperty] private string _localBytesText = "0 KB";

    [ObservableProperty] private bool _isPlayingAudio;
    [ObservableProperty] private double _playbackPositionMs;
    [ObservableProperty] private double _playbackDurationMs = 1;
    [ObservableProperty] private string _playbackTimeText = "00:00 / 00:00";
    [ObservableProperty] private bool _hasPlayableAudio;

    [ObservableProperty] private string _draftSpeaker = string.Empty;
    [ObservableProperty] private string _draftOriginalText = string.Empty;
    [ObservableProperty] private string _draftTranslatedText = string.Empty;

    [ObservableProperty] private bool _isReportStale;
    [ObservableProperty] private string _reportTurkishText = "Toplantı tamamlandığında Türkçe rapor (tür, özet, görüşler, kararlar, görevler) burada görünür.";
    [ObservableProperty] private string _reportEnglishText = "Once a meeting completes, the English report (type, summary, viewpoints, decisions, action items) will appear here.";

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
            WarningBanner = "Kayıt süre sınırına ulaşıldı. Ses dosyası kaydediliyor.";
            StopCaptureCommand.Execute(null);
        });
        _captureEngine.WarningRaised += (_, msg) => Dispatch(() => { WarningBanner = msg; AddLog(msg); });

        _playbackService.PositionUpdated += OnPlaybackPositionUpdated;

        _liveCoordinator.DraftUpdated += OnLiveDraftUpdated;
        _liveCoordinator.FinalCommitted += OnLiveFinalCommitted;
        _liveCoordinator.StatusMessage += (_, msg) => Dispatch(() => AddLog(msg));

        _jobOrchestrator.ProgressChanged += OnJobProgressChanged;
    }

    partial void OnSelectedAppChanged(AppTargetInfo? value) => WarningBanner = value?.WarningMessage;

    partial void OnTranscriptSearchQueryChanged(string value) => ApplyTranscriptFilter();
    partial void OnHideFillersChanged(bool value) => ApplyTranscriptFilter();
    partial void OnHideExcludedSpeechChanged(bool value) => ApplyTranscriptFilter();

    partial void OnSelectedMeetingChanged(MeetingRecord? value)
    {
        if (value is not null && !IsRecording)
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
        AddLog($"Panel hazır. {OsCapabilityBadge}");
    }

    private void RefreshApiKeysBadge()
    {
        var s = _secretStore.Load();
        var soniox = string.IsNullOrWhiteSpace(s.SonioxApiKey) ? "Soniox ✕" : "Soniox ✓";
        var openai = string.IsNullOrWhiteSpace(s.OpenAiApiKey) ? "OpenAI ✕" : "OpenAI ✓";
        ApiKeysBadge = $"{soniox}  |  {openai}";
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
            AddLog("Ayarlar ve şifreli DPAPI anahtarları güncellendi.");
            StatusText = "Ayarlar kaydedildi.";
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

        AddLog($"{CandidateApps.Count} uygulama tarandı (Root PID çözümlendi).");
    }

    [RelayCommand]
    private async Task StartCaptureAsync()
    {
        if (IsRecording)
            return;

        if (SelectedCaptureMode is CaptureMode.DualLoopbackAndMic or CaptureMode.LoopbackOnly && SelectedApp is null)
        {
            WarningBanner = "Process Loopback için hedef bir uygulama seçin veya Yalnızca Mikrofon (MicOnly) moduna geçin.";
            return;
        }

        try
        {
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
            ReportTurkishText = "Rapor, toplantı sonrası transkript hazır olduğunda üretilebilir.";
            ReportEnglishText = "The report can be generated once the final transcript is ready.";
            DraftOriginalText = string.Empty;
            DraftTranslatedText = string.Empty;
            WarningBanner = SelectedApp?.WarningMessage;

            var glossary = BuildGlossary();
            _activeRecordingMeeting = new MeetingRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(MeetingTitle) ? $"Toplantı {DateTime.Now:HH:mm}" : MeetingTitle.Trim(),
                CaptureMode = SelectedCaptureMode,
                LocalMultiSpeaker = LocalMultiSpeaker,
                TargetAppName = SelectedApp?.ProcessName,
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
                SelectedApp,
                MicrophoneDeviceId: _settings.SelectedMicrophoneDeviceId);

            await _captureEngine.StartAsync(captureOpts);

            if (LiveTranslationEnabled)
            {
                var secrets = _secretStore.Load();
                if (!string.IsNullOrWhiteSpace(secrets.SonioxApiKey))
                {
                    try
                    {
                        using var liveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await _liveCoordinator.StartAsync(_activeRecordingMeeting, glossary, liveTimeout.Token);
                        AddLog("Canlı altyazı bağlantısı açıldı.");
                    }
                    catch (Exception ex)
                    {
                        await _liveCoordinator.StopAsync();
                        WarningBanner = $"Canlı altyazı açılamadı. Yerel ses kaydı sürüyor. {ex.Message}";
                    }
                }
                else
                {
                    WarningBanner = "Soniox API anahtarı tanımlı değil (⚙ Ayarlar'dan ekleyebilirsiniz) — yerel çökme korumalı PCM kaydı aktif.";
                    AddLog("API anahtarı yok; yerel WASAPI kaydı modunda çalışıyor.");
                }
            }

            IsRecording = true;
            StatusText = $"Kayıt Aktif • {SelectedCaptureMode}";
            AddLog($"Kayıt başladı: {_activeRecordingMeeting.Title} ({SelectedCaptureMode})");
        }
        catch (Exception ex)
        {
            WarningBanner = $"Kayıt başlatılamadı: {ex.Message}";
            AddLog($"HATA: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task StopCaptureAsync()
    {
        if (!IsRecording)
            return;

        try
        {
            StatusText = "Kayıt durduruluyor ve disk tamponları yazılıyor...";
            var sessionResult = await _captureEngine.StopAsync();
            RemoteVuPercent = 0;
            LocalVuPercent = 0;

            if (_activeRecordingMeeting is not null)
            {
                var secrets = _secretStore.Load();
                bool transcribe = !string.IsNullOrWhiteSpace(secrets.SonioxApiKey);
                _activeRecordingMeeting.DurationMs = sessionResult.DurationMs;
                _activeRecordingMeeting.AudioTracksJson = JsonSerializer.Serialize(sessionResult.Tracks);
                _activeRecordingMeeting.Status = transcribe ? MeetingStatus.Encoding : MeetingStatus.Recorded;
                await _repository.UpsertMeetingAsync(_activeRecordingMeeting);
                try
                {
                    await _liveCoordinator.StopAsync();
                }
                catch (Exception ex)
                {
                    AddLog($"Canlı altyazı kapanış hatası: {ex.Message}");
                }
                IsRecording = false;

                AddLog($"Kayıt bitti ({TimeSpan.FromMilliseconds(sessionResult.DurationMs):mm\\:ss}, {sessionResult.Tracks.Count} kanal .pcm kaydedildi).");

                if (transcribe)
                {
                    _jobOrchestrator.EnqueueMeeting(_activeRecordingMeeting.Id);
                    StatusText = "Konuşmacı bazlı transkript kuyruğa alındı.";
                }
                else
                {
                    StatusText = "Ses kaydı hazır. Transkript için Soniox anahtarını ekleyin.";
                }

                var finishedId = _activeRecordingMeeting.Id;
                _activeRecordingMeeting = null;
                await RefreshMeetingsAsync();
                SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == finishedId);
            }
            IsRecording = false;
        }
        catch (Exception ex)
        {
            IsRecording = _captureEngine.IsRunning;
            WarningBanner = $"Durdurma hatası: {ex.Message}";
            AddLog($"HATA: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportAudioFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Toplantı Ses/Video Dosyası Seç",
            Filter = "Medya Dosyaları (*.wav;*.mp3;*.m4a;*.mp4)|*.wav;*.mp3;*.m4a;*.mp4|Tüm Dosyalar (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var id = Guid.NewGuid().ToString("N");
            var dir = Path.Combine(_settings.RecordingsDirectory, id);
            Directory.CreateDirectory(dir);

            var destM4a = Path.Combine(dir, "imported.m4a");
            StatusText = "Dosya MediaFoundation ile 64 kbps M4A formatına hazırlanıyor...";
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
                TotalSamplesWritten: 0);

            bool transcribe = !string.IsNullOrWhiteSpace(_secretStore.Load().SonioxApiKey);
            var meeting = new MeetingRecord
            {
                Id = id,
                Title = Path.GetFileNameWithoutExtension(dialog.FileName),
                CaptureMode = CaptureMode.FileImport,
                LiveTranslationEnabled = false,
                Status = transcribe ? MeetingStatus.Transcribing : MeetingStatus.Recorded,
                DurationMs = (long)duration.TotalMilliseconds,
                AudioTracksJson = JsonSerializer.Serialize(new[] { track }),
                PlaybackAudioPath = destM4a,
                GlossaryJson = JsonSerializer.Serialize(BuildGlossary())
            };

            await _repository.UpsertMeetingAsync(meeting);
            await RefreshMeetingsAsync();
            SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == id);

            if (transcribe)
            {
                _jobOrchestrator.EnqueueMeeting(meeting.Id);
                StatusText = $"İçe aktarıldı ve STT kuyruğuna eklendi: {meeting.Title}";
            }
            else
            {
                StatusText = "Dosya içe aktarıldı. Transkript için Soniox anahtarını ekleyin.";
            }

            AddLog($"Dosya içe aktarıldı: {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            WarningBanner = $"İçe aktarma hatası: {ex.Message}";
            AddLog($"HATA: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RunOrRefreshAnalysisAsync()
    {
        if (SelectedMeeting is null || IsRecording)
            return;

        try
        {
            var meeting = await _repository.GetMeetingAsync(SelectedMeeting.Id);
            if (meeting is null || meeting.Status == MeetingStatus.Live)
                return;
            var secrets = _secretStore.Load();
            if (meeting.TranscriptSource != TranscriptSourceMode.AsyncRefined && string.IsNullOrWhiteSpace(secrets.SonioxApiKey))
            {
                WarningBanner = "Transkript için Ayarlar'dan Soniox anahtarını ekleyin.";
                return;
            }
            if (meeting.TranscriptSource == TranscriptSourceMode.AsyncRefined && string.IsNullOrWhiteSpace(secrets.OpenAiApiKey))
            {
                WarningBanner = "Rapor için Ayarlar'dan OpenAI anahtarını ekleyin.";
                return;
            }

            StatusText = _jobOrchestrator.EnqueueMeeting(meeting.Id, requestReport: true)
                ? "Toplantı analiz kuyruğuna alındı." : "Bu toplantının işlemi zaten sırada.";
        }
        catch (Exception ex)
        {
            WarningBanner = $"Analiz hatası: {ex.Message}";
            AddLog($"HATA: {ex.Message}");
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
            _playbackService.SeekAndPlay(item.StartMs);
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
        AddLog($"Konuşmacı güncellendi: {speaker.RawLabel} → {speaker.DisplayName}");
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
        AddLog(speaker.IsFiltered ? $"Rapora dahil edildi: {speaker.DisplayName}" : $"Rapor dışında bırakıldı: {speaker.DisplayName}");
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
            WarningBanner = "Birleştirme hedefi olarak farklı bir konuşmacı seçin.";
            return;
        }

        try
        {
            await _repository.MergeSpeakerAsync(source.SpeakerId, target.SpeakerId);
            AddLog($"Konuşmacı birleştirildi: {source.DisplayName} → {target.DisplayName}");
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
            StatusText = $"{exported} kanal WAV olarak kaydedildi.";
            AddLog($"{exported} ham PCM kanalı WAV dosyasına sarıldı.");
            OpenRecordingsFolder();
        }
        else
        {
            WarningBanner = "Bu toplantıda dönüştürülecek ham .pcm kaydı bulunamadı.";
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
            Filter = "Markdown (*.md)|*.md"
        };
        if (dlg.ShowDialog() != true || _loadedMeetingId != meeting.Id)
            return;

        var md = _exporter.BuildMarkdown(meeting, _loadedReport, _loadedSpeakerRecords, _loadedSegments, isReportStale: IsReportStale);
        File.WriteAllText(dlg.FileName, md);
        StatusText = $"Markdown dışa aktarıldı: {Path.GetFileName(dlg.FileName)}";
        AddLog($"Markdown kaydedildi: {dlg.FileName}");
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
            Filter = "JSON (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true || _loadedMeetingId != meeting.Id)
            return;

        var json = _exporter.BuildJson(meeting, _loadedReport, _loadedSpeakerRecords, _loadedSegments, isReportStale: IsReportStale);
        File.WriteAllText(dlg.FileName, json);
        StatusText = $"JSON dışa aktarıldı: {Path.GetFileName(dlg.FileName)}";
        AddLog($"JSON kaydedildi: {dlg.FileName}");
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
        try
        {
            var (speakers, segments) = await _repository.GetTranscriptAsync(meeting.Id);
            var translations = await _repository.GetTranslationsBySegmentAsync(meeting.Id);
            var reportRec = await _repository.GetLatestReportAsync(meeting.Id);
            if (loadVersion != _detailLoadVersion || IsRecording || SelectedMeeting?.Id != meeting.Id)
                return;

            bool meetingChanged = _loadedMeetingId != meeting.Id;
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

            var spkMap = speakers.ToDictionary(s => s.Id);
            _allLoadedCaptions = segments.Select(segment =>
            {
                var speaker = spkMap.GetValueOrDefault(segment.SpeakerId);
                bool excluded = speaker?.IsFiltered == true || segment.IsExcludedFromReport;
                return new CaptionDisplayItem(
                    segment.Id, segment.StartMs, segment.EndMs, ReportExporter.FormatTimestamp(segment.StartMs),
                    speaker?.DisplayName ?? "Konuşmacı belirsiz",
                    segment.PrimaryLanguage, segment.EffectiveText, translations.GetValueOrDefault(segment.Id),
                    segment.IsFiller, excluded,
                    excluded ? "Rapor dışı" : speaker?.NeedsReview == true ? "Konuşmacı incelenecek" : null,
                    segment.IsExcludedFromReport, CanChangeReportInclusion: !segment.IsFiller && speaker?.IsFiltered != true);
            }).ToList();
            ApplyTranscriptFilter();

            if (meetingChanged || !HasPlayableAudio)
                LoadPlayback(ResolvePlayableAudioPath(meeting));
            if (!string.IsNullOrWhiteSpace(meeting.ErrorMessage))
                WarningBanner = meeting.ErrorMessage;

            ReportEvidence.Clear();
            _loadedReport = reportRec is null ? null : JsonSerializer.Deserialize<BilingualMeetingReport>(reportRec.ReportJson);
            if (_loadedReport is null || reportRec is null)
            {
                IsReportStale = false;
                ReportTurkishText = "Rapor hazır olduğunda burada görünür.";
                ReportEnglishText = "The report will appear here when ready.";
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
                WarningBanner = $"Toplantı yüklenirken hata: {ex.Message}";
            }
        }
    }

    private bool HasLoadedMeeting() =>
        !IsRecording && _loadedMeetingId is not null && _loadedMeetingId == SelectedMeeting?.Id;

    private bool LoadPlayback(string? path)
    {
        if (path is not null && path == _playbackPath && HasPlayableAudio)
            return true;
        try
        {
            _playbackService.Stop();
            HasPlayableAudio = false;
            _playbackPath = null;
            PlaybackTimeText = "Ses yok";
            if (path is null)
                return false;
            _playbackService.Load(path);
            _playbackPath = path;
            HasPlayableAudio = true;
            return true;
        }
        catch (Exception ex)
        {
            PlaybackTimeText = "Ses açılamadı";
            WarningBanner = $"Yerel oynatma hatası: {ex.Message}";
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
                string kb = $"{ch.TotalBytesCaptured / 1024.0:F0} KB";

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
                PlaybackTimeText = $"{TimeSpan.FromMilliseconds(e.PositionMs):mm\\:ss} / {TimeSpan.FromMilliseconds(e.TotalDurationMs):mm\\:ss}";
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
            DraftSpeaker = $"{e.SpeakerLabel} [{e.OriginalLanguage}]";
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
            StatusText = $"[{e.Status}] {e.Message}";
            AddLog($"Job {e.MeetingId[..Math.Min(6, e.MeetingId.Length)]}: {e.Status} - {e.Message}");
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
        var selectedId = SelectedMeeting?.Id;
        var list = await _repository.ListMeetingsAsync();
        Meetings.Clear();
        foreach (var item in list)
            Meetings.Add(item);

        if (selectedId is not null)
            SelectedMeeting = Meetings.FirstOrDefault(m => m.Id == selectedId);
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
