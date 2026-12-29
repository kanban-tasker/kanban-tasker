using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class NullableToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value == null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
