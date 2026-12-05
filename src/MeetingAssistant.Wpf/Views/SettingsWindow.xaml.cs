using System.Windows;
using System.Windows.Media;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;

namespace MeetingAssistant.Wpf.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ApiSecrets _existingSecrets;

    public SettingsWindow(AppSettings settings, ISecretStore secretStore, AudioDeviceWatcher deviceWatcher)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        _settings = settings;
        _secretStore = secretStore;
        _existingSecrets = secretStore.Load();
        AiProviderLabel.Text = AppText.Format("Message202", (_settings.OpenAiReportModel));
        StoragePathLabel.Text = _settings.RecordingsDirectory;

        SetKeyStatus(SonioxStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.SonioxApiKey));
        SetKeyStatus(OpenAiStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.OpenAiApiKey));

        var devices = deviceWatcher.GetCaptureDevices();
        MicComboBox.ItemsSource = devices;
        MicComboBox.SelectedItem = devices.FirstOrDefault(d => d.DeviceId == _settings.SelectedMicrophoneDeviceId)
            ?? devices.FirstOrDefault(d => d.IsDefault)
            ?? devices.FirstOrDefault();

        LocalNameBox.Text = _settings.LocalUserDisplayName;
        PrefLangCombo.SelectedIndex = string.Equals(_settings.PreferredLanguage, "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        MinSpkSlider.Value = Math.Clamp(_settings.MinSpeakerTotalSec, 5, 15);
        MaxMinSlider.Value = Math.Clamp(_settings.MaxMeetingMinutes, 15, 120);
        MinSpkValueText.Text = AppText.Format("Message203", (MinSpkSlider.Value));
        MaxMinValueText.Text = AppText.Format("Message204", (MaxMinSlider.Value));

        LiveVadCheck.IsChecked = _settings.EnableLiveMicVadGate;
        HpfCheck.IsChecked = _settings.EnableOptionalHighPassFilter;
        AutoReportCheck.IsChecked = _settings.AutoGenerateReport;
        Presentation.LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        AiProviderLabel.Text = AppText.Format("Message202", _settings.OpenAiReportModel);
        SetKeyStatus(SonioxStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.SonioxApiKey));
        SetKeyStatus(OpenAiStatusLabel, !string.IsNullOrWhiteSpace(_existingSecrets.OpenAiApiKey));
        MinSpkValueText.Text = AppText.Format("Message203", MinSpkSlider.Value);
        MaxMinValueText.Text = AppText.Format("Message204", MaxMinSlider.Value);
        MicComboBox.Items.Refresh();
    }

    protected override void OnClosed(EventArgs e)
    {
        Presentation.LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    private static void SetKeyStatus(System.Windows.Controls.TextBlock label, bool hasKey)
    {
        label.Text = hasKey ? AppText.Get("Message205") : AppText.Get("Message206");
        label.Foreground = new SolidColorBrush(hasKey ? Color.FromRgb(34, 197, 94) : Color.FromRgb(245, 158, 11));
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
        var newSoniox = string.IsNullOrWhiteSpace(SonioxKeyBox.Password) ? _existingSecrets.SonioxApiKey : SonioxKeyBox.Password.Trim();
        var newOpenAi = string.IsNullOrWhiteSpace(OpenAiKeyBox.Password) ? _existingSecrets.OpenAiApiKey : OpenAiKeyBox.Password.Trim();
        _secretStore.Save(new ApiSecrets(newSoniox, newOpenAi));

        if (MicComboBox.SelectedItem is AudioInputDeviceInfo mic)
            _settings.SelectedMicrophoneDeviceId = mic.DeviceId;

        _settings.LocalUserDisplayName = string.IsNullOrWhiteSpace(LocalNameBox.Text) ? "Ben" : LocalNameBox.Text.Trim();
        _settings.PreferredLanguage = PrefLangCombo.SelectedIndex == 1 ? "en" : "tr";
        _settings.MinSpeakerTotalSec = MinSpkSlider.Value;
        _settings.MaxMeetingMinutes = (int)MaxMinSlider.Value;
        _settings.EnableLiveMicVadGate = LiveVadCheck.IsChecked == true;
        _settings.EnableOptionalHighPassFilter = HpfCheck.IsChecked == true;
        _settings.AutoGenerateReport = AutoReportCheck.IsChecked == true;
        _settings.Save();

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
