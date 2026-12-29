using Microsoft.UI.Xaml.Data;
using System;
using KanbanTasker.Presentation.Models;

namespace KanbanTasker.WinUI.Converters;

public sealed class DateTimeOffsetToFriendlyTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not DateTimeOffset dueAt)
        {
            return "No due date";
        }

        return TaskDatePresentation.FormatFriendlyInstant(dueAt, DateTimeOffset.Now);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
