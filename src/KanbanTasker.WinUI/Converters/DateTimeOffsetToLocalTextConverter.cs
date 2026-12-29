using System;
using System.Globalization;
using Microsoft.UI.Xaml.Data;

namespace KanbanTasker.WinUI.Converters;

public sealed class DateTimeOffsetToLocalTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not DateTimeOffset timestamp)
        {
            return string.Empty;
        }

        var local = timestamp.ToLocalTime();
        return local.ToString("MMM d, yyyy, h:mm tt", CultureInfo.CurrentCulture);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
