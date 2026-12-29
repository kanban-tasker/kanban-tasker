using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace KanbanTasker.WinUI.Converters;

public sealed class AiChatRoleVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var role = value?.ToString();
        var expectedRole = parameter?.ToString();
        return string.Equals(role, expectedRole, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => value;
}
