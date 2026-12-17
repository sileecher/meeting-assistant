using System.Windows;

namespace MeetingAssistant.Wpf.Presentation;

internal static class ThemeService
{
    private static ResourceDictionary? _darkPalette;

    public static void Apply(bool useDarkTheme)
    {
        var application = Application.Current;
        if (application is null) return;
        application.Dispatcher.VerifyAccess();
        var dictionaries = application.Resources.MergedDictionaries;
        if (useDarkTheme)
        {
            _darkPalette ??= new ResourceDictionary
            {
                Source = new Uri("/MeetingAssistant;component/Resources/Colors.Dark.xaml", UriKind.Relative)
            };
            if (!dictionaries.Contains(_darkPalette))
                dictionaries.Add(_darkPalette);
        }
        else if (_darkPalette is not null)
        {
            dictionaries.Remove(_darkPalette);
        }

        // Let WPF theme the title bars and native controls alongside the app palette.
#pragma warning disable WPF0001
        application.ThemeMode = useDarkTheme ? ThemeMode.Dark : ThemeMode.None;
#pragma warning restore WPF0001
    }
}
