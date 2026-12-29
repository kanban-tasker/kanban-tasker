using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters
{
    public sealed class StringToInfoBarSeverityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            var severity = value as string;
            return severity?.Trim().ToLowerInvariant() switch
            {
                "warning" => InfoBarSeverity.Warning,
                "error" => InfoBarSeverity.Error,
                "success" => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
            => throw new NotSupportedException();
    }
}
