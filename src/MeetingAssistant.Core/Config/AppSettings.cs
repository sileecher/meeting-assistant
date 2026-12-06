using System.Text.Json;

namespace MeetingAssistant.Core.Config;

public sealed class AppSettings
{
    private string? _loadedSettingsPath;
    public string DataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MeetingAssistant");

    public string? SelectedMicrophoneDeviceId { get; set; }
    public int MaxMeetingMinutes { get; set; } = 60;

    public TimeSpan GetMeetingDurationLimit() => TimeSpan.FromMinutes(Math.Clamp(MaxMeetingMinutes, 1, 300));

    /// <summary>
    /// Speakers below this total speaking time are marked for review.
    /// </summary>
    public double MinSpeakerTotalSec { get; set; } = 8.0;

    /// <summary>
    /// Isolated filler utterances shorter than this threshold are flagged as fillers.
    /// Meaningful short answers from main speakers ("Evet", "Tamam") are preserved.
    /// </summary>
    public int MaxFillerDurationMs { get; set; } = 700;

    /// <summary>
    /// Low threshold (150ms) ensures short single-word answers ("Evet", "Hayır", "Tamam") are never clipped.
    /// </summary>
    public int LiveVadMinSpeechMs { get; set; } = 150;

    public int LiveVadPreRollMs { get; set; } = 300;
    public int LiveVadHangoverMs { get; set; } = 600;
    public float LiveVadThreshold { get; set; } = 0.50f;
    public bool EnableLiveMicVadGate { get; set; } = true;

    public int HealthSilenceAlertSec { get; set; } = 30;
    public int MaxEndpointDelayMs { get; set; } = 900;

    /// <summary>
    /// Raw audio is sent by default; optional HPF is only enabled when proven helpful in Phase 0B.
    /// </summary>
    public bool EnableOptionalHighPassFilter { get; set; } = false;
    public float HighPassCutoffHz { get; set; } = 80f;

    public int AacBitrateBps { get; set; } = 64_000; // ~29 MB/hour

    public string PreferredLanguage { get; set; } = "tr";
    public string ApplicationLanguage { get; set; } = "tr-TR";
    public string LocalUserDisplayName { get; set; } = "Ben";
    public bool EnableLiveTranslationByDefault { get; set; }
    // Legacy preference retained for settings compatibility; analysis always requires an explicit action.
    public bool AutoGenerateReport { get; set; } = false;
    public bool EnableLiveTtsByDefault { get; set; } = false;

    public string OpenAiApiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAiReportModel { get; set; } = "gpt-5.4-mini";
    public string SileroVadModelPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Assets", "silero_vad.onnx");

    public string LocalModelId { get; set; } = "small";
    public string LocalRuntime { get; set; } = "auto";
    public int LocalThreads { get; set; } = 2;
    public bool EnableAutomaticDiarization { get; set; } = true;
    public int DiarizationExpectedSpeakers { get; set; } = 0;
    public float DiarizationClusterThreshold { get; set; } = 0.50f;
    public string ModelsDirectory => Path.Combine(DataDirectory, "models");

    public string DatabasePath => Path.Combine(DataDirectory, "meetings.db");
    public string RecordingsDirectory => Path.Combine(DataDirectory, "recordings");
    public string SecretsPath => Path.Combine(DataDirectory, "secrets.dpapi");
    public string SettingsJsonPath => _loadedSettingsPath ?? Path.Combine(DataDirectory, "settings.json");

    public static AppSettings LoadOrDefault()
        => LoadOrDefault(new AppSettings().SettingsJsonPath);

    /// <summary>Retains the discovery path so redirected data storage does not lose preferences on restart.</summary>
    public static AppSettings LoadOrDefault(string settingsPath)
    {
        var defaults = new AppSettings();
        try
        {
            defaults._loadedSettingsPath = Path.GetFullPath(settingsPath);
            if (File.Exists(defaults.SettingsJsonPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(defaults.SettingsJsonPath));
                if (loaded is not null)
                {
                    loaded._loadedSettingsPath = defaults._loadedSettingsPath;
                    return loaded;
                }
            }
        }
        catch { }
        return defaults;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(SettingsJsonPath))!);
        File.WriteAllText(SettingsJsonPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
