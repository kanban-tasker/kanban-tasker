using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace KanbanTasker.WinUI.Behaviors;

/// <summary>Dialogs live in a popup, outside the window content's theme inheritance.</summary>
public static class DialogTheme
{
    public static readonly DependencyProperty FollowWindowProperty = DependencyProperty.RegisterAttached(
        "FollowWindow", typeof(bool), typeof(DialogTheme), new PropertyMetadata(false, OnFollowWindowChanged));

    public static bool GetFollowWindow(DependencyObject target) => (bool)target.GetValue(FollowWindowProperty);
    public static void SetFollowWindow(DependencyObject target, bool value) => target.SetValue(FollowWindowProperty, value);

    private static void OnFollowWindowChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ContentDialog dialog) return;
        dialog.Loaded -= OnLoaded;
        dialog.Unloaded -= OnUnloaded;
        if ((bool)args.NewValue)
        {
            dialog.Loaded += OnLoaded;
            dialog.Unloaded += OnUnloaded;
            BindToWindow(dialog);
        }
        else dialog.ClearValue(FrameworkElement.RequestedThemeProperty);
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => BindToWindow((ContentDialog)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) =>
        ((ContentDialog)sender).ClearValue(FrameworkElement.RequestedThemeProperty);

    private static void BindToWindow(ContentDialog dialog)
    {
        if ((dialog.XamlRoot?.Content ?? App.MainWindow?.Content) is not FrameworkElement root) return;
        dialog.SetBinding(FrameworkElement.RequestedThemeProperty, new Binding
        {
            Source = root,
            Path = new PropertyPath(nameof(FrameworkElement.ActualTheme)),
            Mode = BindingMode.OneWay
        });
    }
}
