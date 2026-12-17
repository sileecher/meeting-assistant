using System.Windows;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Wpf.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ISonioxSecretStore _sonioxSecretStore;
    private readonly ApiSecrets _existingSecrets;
    private bool _hasExistingSonioxKey;
    private bool _clearSonioxKeyRequested;
    private readonly LocalModelManager _models;
    private readonly MeetingAssistant.Core.Data.IMeetingRepository? _repository;
    private CancellationTokenSource? _download;
    private CancellationTokenSource? _diarizationDownload;

    public SettingsWindow(
        AppSettings settings,
        ISecretStore secretStore,
        AudioDeviceWatcher deviceWatcher,
        LocalModelManager models,
        MeetingAssistant.Core.Data.IMeetingRepository? repository = null,
        ISonioxSecretStore? sonioxSecretStore = null)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        _settings = settings;
        _models = models;
        _repository = repository;
        _sonioxSecretStore = sonioxSecretStore ?? new DpapiSonioxSecretStore(settings);
        ModelCombo.ItemsSource = LocalModelManager.Catalog;
        ModelCombo.SelectedItem = LocalModelManager.Catalog.FirstOrDefault(m => m.Id == settings.LocalModelId)
            ?? LocalModelManager.Catalog.FirstOrDefault(m => m.Id == "small")
            ?? LocalModelManager.Catalog[0];
        RuntimeCombo.SelectedIndex = settings.LocalRuntime == "cpu" ? 1 : 0;
        RefreshModelStatus();
        _secretStore = secretStore;
        _existingSecrets = secretStore.Load();
        _hasExistingSonioxKey = _sonioxSecretStore.HasSonioxAsyncApiKey();
        AiProviderLabel.Text = AppText.Format("Message202", (_settings.OpenAiReportModel));
        StoragePathLabel.Text = _settings.RecordingsDirectory;

        SetKeyStatus(OpenAiStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.OpenAiApiKey));
        SetKeyStatus(SonioxStatusLabel, _hasExistingSonioxKey);
        SonioxModelBox.Text = string.IsNullOrWhiteSpace(_settings.SonioxAsyncModel)
            ? AppSettings.DefaultSonioxAsyncModel
            : _settings.SonioxAsyncModel;

        var devices = deviceWatcher.GetCaptureDevices();
        MicComboBox.ItemsSource = devices;
        MicComboBox.SelectedItem = devices.FirstOrDefault(d => d.DeviceId == _settings.SelectedMicrophoneDeviceId)
            ?? devices.FirstOrDefault(d => d.IsDefault)
            ?? devices.FirstOrDefault();

        LocalNameBox.Text = _settings.LocalUserDisplayName;
        OpenAiModelBox.Text = _settings.OpenAiReportModel;
        InputBudgetBox.Text = _settings.AnalysisInputTokenLimit.ToString();
        OutputBudgetBox.Text = _settings.AnalysisOutputTokenLimit.ToString();
        PrefLangCombo.SelectedIndex = _settings.PreferredLanguage == "mixed" ? 3 : _settings.PreferredLanguage == "en" ? 2 : _settings.PreferredLanguage == "tr" ? 1 : 0;

        MinSpkSlider.Value = Math.Clamp(_settings.MinSpeakerTotalSec, 5, 15);
        MaxMinSlider.Value = Math.Clamp(_settings.MaxMeetingMinutes, 15, 120);
        MinSpkValueText.Text = AppText.Format("Message203", (MinSpkSlider.Value));
        MaxMinValueText.Text = AppText.Format("Message204", (MaxMinSlider.Value));

        LiveVadCheck.IsChecked = _settings.EnableLiveMicVadGate;
        HpfCheck.IsChecked = _settings.EnableOptionalHighPassFilter;
        VoiceProfilesCheck.IsChecked = _settings.EnableLocalVoiceProfiles;
        AutoReportCheck.IsChecked = _settings.AutoGenerateReport;
        AutoDiarizationCheck.IsChecked = _settings.EnableAutomaticDiarization;
        RefreshDiarizationStatus();
        _ = LoadUsageSummaryAsync();
        Presentation.LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private async Task LoadUsageSummaryAsync()
    {
        if (_repository is null) return;
        try
        {
            var summary = await _repository.GetAggregateUsageSummaryAsync();
            var costText = summary.TotalEstimatedCost.HasValue
                ? $"{summary.TotalEstimatedCost.Value:F4} {summary.CostCurrency ?? "USD"}"
                : "-";
            UsageSummaryText.Text = AppText.Format("Analysis.UsageSummary",
                summary.TotalAttempts, summary.SucceededAttempts, summary.FailedBillableAttempts,
                summary.KnownInputTokens, summary.KnownOutputTokens, summary.KnownReasoningTokens, costText);
        }
        catch { }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        AiProviderLabel.Text = AppText.Format("Message202", _settings.OpenAiReportModel);
        SetKeyStatus(OpenAiStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.OpenAiApiKey));
        SetKeyStatus(SonioxStatusLabel, !_clearSonioxKeyRequested && (_hasExistingSonioxKey || !string.IsNullOrWhiteSpace(SonioxKeyBox.Password)));
        MinSpkValueText.Text = AppText.Format("Message203", MinSpkSlider.Value);
        MaxMinValueText.Text = AppText.Format("Message204", MaxMinSlider.Value);
        MicComboBox.Items.Refresh();
        RefreshModelStatus();
        RefreshDiarizationStatus();
    }

    private void OnClearSonioxKey(object sender, RoutedEventArgs e)
    {
        SonioxKeyBox.Clear();
        _clearSonioxKeyRequested = true;
        _hasExistingSonioxKey = false;
        SetKeyStatus(SonioxStatusLabel, false);
    }

    protected override void OnClosed(EventArgs e)
    {
        _download?.Cancel();
        _diarizationDownload?.Cancel();
        Presentation.LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    private static void SetKeyStatus(System.Windows.Controls.TextBlock label, bool hasKey)
    {
        label.Text = hasKey ? AppText.Get("Message205") : AppText.Get("Message206");
        label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, hasKey ? "AccentGreen" : "AccentAmber");
    }

    private void OnMinSpkSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MinSpkValueText is not null)
            MinSpkValueText.Text = AppText.Format("Message207", (e.NewValue));
    }

    private void OnMaxMinSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MaxMinValueText is not null)
            MaxMinValueText.Text = AppText.Format("Message208", (e.NewValue));
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!_settings.TryParseAnalysisLimits(InputBudgetBox.Text, OutputBudgetBox.Text, out var inputLimit, out var outputLimit)
            || LocalNameBox.Text.Trim().Length > 120
            || !System.Text.RegularExpressions.Regex.IsMatch(OpenAiModelBox.Text.Trim(), @"^[A-Za-z0-9][A-Za-z0-9._:-]{0,119}$")
            || !System.Text.RegularExpressions.Regex.IsMatch(SonioxModelBox.Text.Trim(), @"^[A-Za-z0-9][A-Za-z0-9._:-]{0,119}$"))
        {
            ConfirmationDialog.ShowMessage(AppText.Get("Settings.InvalidInput"), AppText.Get("SettingsTitle"));
            return;
        }
        var newOpenAi = string.IsNullOrWhiteSpace(OpenAiKeyBox.Password) ? _existingSecrets.OpenAiApiKey : OpenAiKeyBox.Password.Trim();
        // Offline sessions deliberately do not load keys. A blank field must preserve the
        // encrypted file without decrypting or overwriting an existing credential.
        if (!string.IsNullOrWhiteSpace(OpenAiKeyBox.Password) ||
            Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") != "1")
            _secretStore.Save(new ApiSecrets(newOpenAi));

        // Soniox Async key is stored in its own separate, versioned DPAPI record; saving/clearing never touches OpenAI.
        if (_clearSonioxKeyRequested && string.IsNullOrWhiteSpace(SonioxKeyBox.Password))
        {
            _sonioxSecretStore.ClearSonioxAsyncApiKey();
        }
        else if (!string.IsNullOrWhiteSpace(SonioxKeyBox.Password))
        {
            _sonioxSecretStore.SaveSonioxAsyncApiKey(SonioxKeyBox.Password.Trim());
        }

        if (MicComboBox.SelectedItem is AudioInputDeviceInfo mic)
            _settings.SelectedMicrophoneDeviceId = mic.DeviceId;

        _settings.LocalUserDisplayName = string.IsNullOrWhiteSpace(LocalNameBox.Text) ? "Ben" : LocalNameBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(OpenAiModelBox.Text))
            _settings.OpenAiReportModel = OpenAiModelBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(SonioxModelBox.Text))
            _settings.SonioxAsyncModel = SonioxModelBox.Text.Trim();
        _settings.AnalysisInputTokenLimit = inputLimit;
        _settings.AnalysisOutputTokenLimit = outputLimit;
        if (ModelCombo.SelectedItem is LocalModel model) _settings.LocalModelId = model.Id;
        _settings.LocalRuntime = RuntimeCombo.SelectedIndex == 1 ? "cpu" : "auto";
        _settings.PreferredLanguage = PrefLangCombo.SelectedIndex == 3 ? "mixed" : PrefLangCombo.SelectedIndex == 2 ? "en" : PrefLangCombo.SelectedIndex == 1 ? "tr" : "auto";
        _settings.MinSpeakerTotalSec = MinSpkSlider.Value;
        _settings.MaxMeetingMinutes = (int)MaxMinSlider.Value;
        _settings.EnableLiveMicVadGate = LiveVadCheck.IsChecked == true;
        _settings.EnableOptionalHighPassFilter = HpfCheck.IsChecked == true;
        _settings.EnableLocalVoiceProfiles = VoiceProfilesCheck.IsChecked == true;
        _settings.AutoGenerateReport = AutoReportCheck.IsChecked == true;
        _settings.EnableAutomaticDiarization = AutoDiarizationCheck.IsChecked == true;
        _settings.Save();

        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            DialogResult = false;
        Close();
    }

    private void OnModelChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => RefreshModelStatus();
    private void RefreshModelStatus()
    {
        if (_models is null || ModelCombo.SelectedItem is not LocalModel model) return;
        ModelStatus.Text = AppText.Format(_models.IsInstalled(model) ? "Local.Installed" : "Local.NotInstalled", _models.StorageBytes / 1_000_000);
    }
    private async void OnDownloadModel(object sender, RoutedEventArgs e)
    {
        if (_download is not null || ModelCombo.SelectedItem is not LocalModel model) return;
        _download = new CancellationTokenSource();
        DownloadButton.IsEnabled = false; ModelCombo.IsEnabled = false;
        try
        {
            ModelStatus.Text = AppText.Get("Local.Downloading");
            await _models.DownloadAsync(model, new Progress<int>(p => ModelProgress.Value = p), _download.Token);
            await _models.RequireReadyAsync(model, _download.Token);
            RefreshModelStatus();
        }
        catch (OperationCanceledException) { ModelStatus.Text = AppText.Get("Local.DownloadCancelled"); }
        catch (Exception ex) { ModelStatus.Text = AppText.Format("Local.DownloadFailed", ex.Message); }
        finally { _download.Dispose(); _download = null; DownloadButton.IsEnabled = true; ModelCombo.IsEnabled = true; }
    }
    private void OnCancelDownload(object sender, RoutedEventArgs e) => _download?.Cancel();
    private async void OnDeleteModel(object sender, RoutedEventArgs e)
    {
        if (_download is not null || ModelCombo.SelectedItem is not LocalModel model) return;
        if (!ConfirmationDialog.Confirm(AppText.Get("Local.DeleteConfirm"), AppText.Get("Local.Model"))) return;
        try { await _models.DeleteAsync(model, true); RefreshModelStatus(); }
        catch (Exception ex) { ModelStatus.Text = AppText.Format("Local.DownloadFailed", ex.Message); }
    }

    private void RefreshDiarizationStatus()
    {
        if (_models is null) return;
        DiarizationStatus.Text = _models.AreDiarizationModelsInstalled
            ? AppText.Format("Local.DiarizationInstalled", Math.Max(1, _models.DiarizationInstalledBytes / 1_000_000))
            : AppText.Format("Local.DiarizationNotInstalled", Math.Max(1, _models.DiarizationTotalBytes / 1_000_000));
    }

    private async void OnDownloadDiarizationModels(object sender, RoutedEventArgs e)
    {
        if (_diarizationDownload is not null) return;
        _diarizationDownload = new CancellationTokenSource();
        DiarizationDownloadButton.IsEnabled = false;
        try
        {
            DiarizationStatus.Text = AppText.Get("Local.Downloading");
            await _models.DownloadDiarizationModelsAsync(new Progress<int>(p => DiarizationProgress.Value = p), _diarizationDownload.Token);
            await _models.RequireDiarizationReadyAsync(_diarizationDownload.Token);
            RefreshDiarizationStatus();
            RefreshModelStatus();
        }
        catch (OperationCanceledException) { DiarizationStatus.Text = AppText.Get("Local.DownloadCancelled"); }
        catch (Exception ex) { DiarizationStatus.Text = AppText.Format("Local.DownloadFailed", ex.Message); }
        finally { _diarizationDownload.Dispose(); _diarizationDownload = null; DiarizationDownloadButton.IsEnabled = true; }
    }

    private void OnCancelDiarizationDownload(object sender, RoutedEventArgs e) => _diarizationDownload?.Cancel();

    private async void OnDeleteDiarizationModels(object sender, RoutedEventArgs e)
    {
        if (_diarizationDownload is not null) return;
        if (!ConfirmationDialog.Confirm(AppText.Get("Local.DiarizationDeleteConfirm"), AppText.Get("Local.AutoDiarization"))) return;
        try
        {
            await _models.DeleteDiarizationModelsAsync(true);
            RefreshDiarizationStatus();
            RefreshModelStatus();
        }
        catch (Exception ex) { DiarizationStatus.Text = AppText.Format("Local.DownloadFailed", ex.Message); }
    }
}
