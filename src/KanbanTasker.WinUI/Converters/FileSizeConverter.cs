using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class FileSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var bytes = value switch
        {
            long longValue => longValue,
            int intValue => intValue,
            _ => 0
        };

        string[] suffixes = ["B", "KB", "MB", "GB"];
        var size = (double)Math.Max(0, bytes);
        var suffix = 0;
        while (size >= 1024 && suffix < suffixes.Length - 1)
        {
            size /= 1024;
            suffix++;
        }

        return $"{size:0.#} {suffixes[suffix]}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
