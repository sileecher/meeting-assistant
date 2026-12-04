using System.Windows;
using System.Windows.Input;

namespace MeetingAssistant.Wpf.Views;

public partial class FloatingCaptionWindow : Window
{
    public FloatingCaptionWindow()
    {
        InitializeComponent();
    }

    private void OnBorderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
