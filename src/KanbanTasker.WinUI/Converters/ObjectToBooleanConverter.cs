using Microsoft.UI.Xaml.Data;
using System;

namespace KanbanTasker.WinUI.Converters;

public sealed class ObjectToBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value != null;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
