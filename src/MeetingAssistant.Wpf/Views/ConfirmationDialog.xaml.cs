using System.Windows;

namespace MeetingAssistant.Wpf.Views;

public partial class ConfirmationDialog : Window
{
    public ConfirmationDialog(string message, string title, bool requireConfirmation)
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        MessageScroll.MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 220);
        Title = title;
        MessageText.Text = message;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(AppText.Language);
        if (!requireConfirmation)
        {
            CancelAction.Visibility = Visibility.Collapsed;
            ConfirmAction.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty, "OkayAction");
        }
        Presentation.LocalizationService.Instance.LanguageChanged += RefreshLanguage;
    }

    private void RefreshLanguage(object? sender, EventArgs e)
    {
        Title = AppText.TranslateMessage(Title);
        MessageText.Text = AppText.TranslateMessage(MessageText.Text);
    }

    protected override void OnClosed(EventArgs e)
    {
        Presentation.LocalizationService.Instance.LanguageChanged -= RefreshLanguage;
        base.OnClosed(e);
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    public static bool Confirm(string message, string title) => new ConfirmationDialog(message, title, true)
        { Owner = Application.Current?.MainWindow }.ShowDialog() == true;
    public static void ShowMessage(string message, string title)
    {
        var window = new ConfirmationDialog(message, title, false);
        if (Application.Current?.MainWindow is { IsVisible: true } owner) window.Owner = owner;
        window.ShowDialog();
    }
}
