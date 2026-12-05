using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using CommunityToolkit.Mvvm.ComponentModel;
using MeetingAssistant.Core.Config;

namespace MeetingAssistant.Wpf.Presentation;

/// <summary>Changes presentation resources only; no capture, repository or provider dependencies.</summary>
public sealed class LocalizationService : ObservableObject
{
    public static LocalizationService Instance { get; } = new();
    private ResourceDictionary? _resources;
    public string CultureName => AppText.Language;
    public event EventHandler? LanguageChanged;

    public void Apply(string? language)
    {
        Application.Current?.Dispatcher.VerifyAccess();
        var selected = AppText.Normalize(language);
        AppText.SetLanguage(selected);
        var culture = CultureInfo.GetCultureInfo(selected);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        if (Application.Current is { } application)
        {
            application.Dispatcher.VerifyAccess();
            var dictionary = new ResourceDictionary();
            foreach (var pair in AppText.Catalog(selected)) dictionary[pair.Key] = pair.Value;
            var dictionaries = application.Resources.MergedDictionaries;
            if (_resources is not null) dictionaries.Remove(_resources);
            dictionaries.Add(dictionary);
            _resources = dictionary;
            foreach (Window window in application.Windows) window.Language = XmlLanguage.GetLanguage(selected);
        }
        OnPropertyChanged(nameof(CultureName));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool SaveAndApply(AppSettings settings, string? language, out string? error)
    {
        Application.Current?.Dispatcher.VerifyAccess();
        var previous = settings.ApplicationLanguage;
        settings.ApplicationLanguage = AppText.Normalize(language);
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.ApplicationLanguage = previous;
            error = AppText.Format("LanguageSaveError", ex.Message);
            return false;
        }
        Apply(settings.ApplicationLanguage);
        error = null;
        return true;
    }
}
