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
    public bool UseDarkTheme { get; set; }
    public string LocalUserDisplayName { get; set; } = "Ben";
    public bool EnableLiveTranslationByDefault { get; set; }
    // Legacy preference retained for settings compatibility; analysis always requires an explicit action.
    public bool AutoGenerateReport { get; set; } = false;
    public bool EnableLiveTtsByDefault { get; set; } = false;

    public const string DefaultOpenAiReportModel = "gpt-6-luna";
    public const string DefaultOpenAiReasoningEffort = "none";
    public string OpenAiApiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAiReportModel { get; set; } = DefaultOpenAiReportModel;
    public string OpenAiReasoningEffort { get; set; } = DefaultOpenAiReasoningEffort;
    public long AnalysisInputTokenLimit { get; set; } = 64_000;
    public int AnalysisOutputTokenLimit { get; set; } = 8_000;
    public long AnalysisContextWindow { get; set; } = 80_000;
    public decimal? AnalysisInputPricePerMillion { get; set; } = 0.10m;
    public decimal? AnalysisOutputPricePerMillion { get; set; } = 0.50m;
    public decimal? AnalysisCachedInputPricePerMillion { get; set; } = 0.01m;
    public string AnalysisPriceCurrency { get; set; } = "USD";

    public Analysis.AnalysisProviderOptions CreateAnalysisProviderOptions()
    {
        int outputLimit = Math.Clamp(AnalysisOutputTokenLimit, 512, 32_000);
        long contextWindow = Math.Max(AnalysisContextWindow, outputLimit + 1_024);
        long inputLimit = Math.Clamp(AnalysisInputTokenLimit, 1_024, contextWindow);
        Analysis.TokenPricing? pricing = AnalysisInputPricePerMillion is >= 0m && AnalysisOutputPricePerMillion is >= 0m
            ? new Analysis.TokenPricing(
                string.IsNullOrWhiteSpace(AnalysisPriceCurrency) ? "USD" : AnalysisPriceCurrency.Trim(),
                AnalysisInputPricePerMillion.Value,
                AnalysisOutputPricePerMillion.Value,
                AnalysisCachedInputPricePerMillion is >= 0m ? AnalysisCachedInputPricePerMillion.Value : null)
            : null;
        return new Analysis.AnalysisProviderOptions
        {
            Budget = new Analysis.TokenBudgetOptions(
                InputLimit: inputLimit,
                OutputLimit: outputLimit,
                ContextWindow: contextWindow,
                ModelOutputLimit: Math.Max(outputLimit, 8_000)),
            Pricing = pricing
        };
    }

    public string SileroVadModelPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Assets", "silero_vad.onnx");

    public string LocalModelId { get; set; } = "small";
    public string LocalRuntime { get; set; } = "auto";
    public int LocalThreads { get; set; } = 2;
    public bool EnableAutomaticDiarization { get; set; } = true;
    public int DiarizationExpectedSpeakers { get; set; } = 0;
    public float DiarizationClusterThreshold { get; set; } = 0.50f;
    /// <summary>Opt-in local voice profile matching. Always disabled by default.</summary>
    public bool EnableLocalVoiceProfiles { get; set; } = false;
    public string ModelsDirectory => Path.Combine(DataDirectory, "models");

    public const string DefaultSonioxAsyncApiBaseUrl = "https://api.soniox.com/v1";
    public const string DefaultSonioxAsyncModel = "stt-async-v6";
    public string SonioxAsyncApiBaseUrl { get; set; } = DefaultSonioxAsyncApiBaseUrl;
    public string SonioxAsyncModel { get; set; } = DefaultSonioxAsyncModel;

    public string DatabasePath => Path.Combine(DataDirectory, "meetings.db");
    public string RecordingsDirectory => Path.Combine(DataDirectory, "recordings");
    public string SecretsPath => Path.Combine(DataDirectory, "secrets.dpapi");
    public string SonioxSecretsPath => Path.Combine(DataDirectory, "soniox_async_secret.v2.dpapi");
    public string SettingsJsonPath => _loadedSettingsPath ?? Path.Combine(DataDirectory, "settings.json");

    public bool TryParseAnalysisLimits(string inputText, string outputText, out long input, out int output)
    {
        input = 0; output = 0;
        return long.TryParse(inputText, out input) && int.TryParse(outputText, out output)
            && input >= 1_024 && output is >= 512 and <= 32_000
            && input <= AnalysisContextWindow - output;
    }

    public static AppSettings LoadOrDefault()
    {
        var directory = Environment.GetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY");
        if (string.IsNullOrWhiteSpace(directory)) return LoadOrDefault(new AppSettings().SettingsJsonPath);
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("MEETING_ASSISTANT_DATA_DIRECTORY must be absolute.");
        var settings = LoadOrDefault(Path.Combine(directory, "settings.json"));
        // The explicit process override wins over a stale path inside the settings file.
        settings.DataDirectory = Path.GetFullPath(directory);
        return settings;
    }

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
                    if (string.IsNullOrWhiteSpace(loaded.OpenAiReportModel) ||
                        string.Equals(loaded.OpenAiReportModel, "gpt-5.4-mini", StringComparison.OrdinalIgnoreCase))
                    {
                        loaded.OpenAiReportModel = DefaultOpenAiReportModel;
                    }
                    if (string.IsNullOrWhiteSpace(loaded.OpenAiReasoningEffort))
                        loaded.OpenAiReasoningEffort = DefaultOpenAiReasoningEffort;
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
