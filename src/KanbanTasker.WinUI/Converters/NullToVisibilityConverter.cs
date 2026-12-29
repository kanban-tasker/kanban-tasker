using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var isVisible = value != null;
        return isVisible != Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object? ConvertBack(object value, Type targetType, object parameter, string language)
    {
        var isVisible = (Visibility)value == Visibility.Visible;
        return isVisible != Invert ? new object() : null;
    }
}
