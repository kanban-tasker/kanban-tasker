using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KanbanTasker.WinUI.Controls.Scheduler;

/// <summary>ThemeResource bindings on the scheduler's visual root for its code-created visuals.</summary>
public static class SchedulerThemeBrushes
{
    public static readonly DependencyProperty DividerProperty = Register("Divider");
    public static readonly DependencyProperty SecondaryProperty = Register("Secondary");
    public static readonly DependencyProperty PrimaryProperty = Register("Primary");
    public static readonly DependencyProperty EmptyStateProperty = Register("EmptyState");
    public static readonly DependencyProperty TodayProperty = Register("Today");
    public static readonly DependencyProperty AccentProperty = Register("Accent");

    private static DependencyProperty Register(string name) =>
        DependencyProperty.RegisterAttached(name, typeof(Brush), typeof(SchedulerThemeBrushes), new PropertyMetadata(null));

    public static Brush GetDivider(DependencyObject target) => (Brush)target.GetValue(DividerProperty);
    public static void SetDivider(DependencyObject target, Brush value) => target.SetValue(DividerProperty, value);
    public static Brush GetSecondary(DependencyObject target) => (Brush)target.GetValue(SecondaryProperty);
    public static void SetSecondary(DependencyObject target, Brush value) => target.SetValue(SecondaryProperty, value);
    public static Brush GetPrimary(DependencyObject target) => (Brush)target.GetValue(PrimaryProperty);
    public static void SetPrimary(DependencyObject target, Brush value) => target.SetValue(PrimaryProperty, value);
    public static Brush GetEmptyState(DependencyObject target) => (Brush)target.GetValue(EmptyStateProperty);
    public static void SetEmptyState(DependencyObject target, Brush value) => target.SetValue(EmptyStateProperty, value);
    public static Brush GetToday(DependencyObject target) => (Brush)target.GetValue(TodayProperty);
    public static void SetToday(DependencyObject target, Brush value) => target.SetValue(TodayProperty, value);
    public static Brush GetAccent(DependencyObject target) => (Brush)target.GetValue(AccentProperty);
    public static void SetAccent(DependencyObject target, Brush value) => target.SetValue(AccentProperty, value);
}
