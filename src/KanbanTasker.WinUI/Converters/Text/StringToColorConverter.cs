using Microsoft.UI;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using System;

namespace KanbanTasker.WinUI.Converters.Text
{
    public class StringToColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            return (value?.ToString() ?? string.Empty) switch
            {
                "Critical" => new SolidColorBrush(Colors.Crimson),
                "High" => new SolidColorBrush(Colors.IndianRed),
                "Medium" or "Normal" => new SolidColorBrush(Colors.Orange),
                "Low" => new SolidColorBrush(Colors.LimeGreen),
                _ => new SolidColorBrush(Colors.DodgerBlue)
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            return value;
        }
    }
}
