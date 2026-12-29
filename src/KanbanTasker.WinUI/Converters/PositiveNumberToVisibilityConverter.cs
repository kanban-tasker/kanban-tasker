using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class PositiveNumberToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value switch
        {
            int number when number > 0 => Visibility.Visible,
            long number when number > 0 => Visibility.Visible,
            double number when number > 0 => Visibility.Visible,
            _ => Visibility.Collapsed
        };

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
