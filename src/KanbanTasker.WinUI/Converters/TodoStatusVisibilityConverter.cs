using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class TodoStatusVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not string status || string.IsNullOrWhiteSpace(status))
        {
            return Visibility.Collapsed;
        }

        return status.Equals("notStarted", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
