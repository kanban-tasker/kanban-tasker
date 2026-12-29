using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class TodoStatusDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is string status
            ? status switch
            {
                "notStarted" => "Not started",
                "inProgress" => "In progress",
                "completed" => "Completed",
                "waitingOnOthers" => "Waiting on others",
                "deferred" => "Deferred",
                _ => status
            }
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
