using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Wpf.ViewModels;

namespace MeetingAssistant.Wpf.Presentation;

public sealed class UiValueConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string key = parameter?.ToString() ?? "";
        if (key.StartsWith("Page:")) return Equals(value, key[5..]) ? Visibility.Visible : Visibility.Collapsed;
        return key switch
        {
            "Visible" => value is true ? Visibility.Visible : Visibility.Collapsed,
            "Hidden" => value is true ? Visibility.Collapsed : Visibility.Visible,
            "NotEmpty" => !string.IsNullOrWhiteSpace(value?.ToString()) ? Visibility.Visible : Visibility.Collapsed,
            "Empty" => value is int i && i == 0 ? Visibility.Visible : Visibility.Collapsed,
            "Status" => value is MeetingStatus s ? PresentationLabels.Status(s) : "",
            "Date" => value is DateOnly date ? date.ToString("d", AppText.Culture) : "",
            "Message" => AppText.TranslateMessage(value?.ToString()),
            "SegmentLabel" or "SourceLabel" or "AssigneeLabel" or "DueDateLabel" => AppText.Format(key, value),
            "Capture" => value is CaptureMode m ? PresentationLabels.Capture(m) : "",
            "Duration" => value is long ms ? PresentationLabels.Duration(ms) : "",
            "Sidebar" => new GridLength(value is double width && width < 1100 ? 176 : 220),
            _ => value
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => Convert(values[0], targetType, parameter, culture);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => targetTypes.Select(_ => Binding.DoNothing).ToArray();
}
