using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class TodoDateDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not DateTimeOffset date)
        {
            return string.Empty;
        }

        var local = date.ToLocalTime();
        return local.Date == DateTimeOffset.Now.Date
            ? $"Today, {local:t}"
            : local.ToString("MMM d, h:mm tt");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
