using System;
using KanbanTasker.Presentation.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Helpers;

internal static class AgendaListViewport
{
    internal sealed record TaskViewport(int TaskId, double Offset);

    internal static int? FirstVisibleTask(ListView list, ScrollViewer scroll)
        => CaptureFirstVisibleTask(list, scroll)?.TaskId;

    internal static TaskViewport? CaptureFirstVisibleTask(ListView list, ScrollViewer scroll)
    {
        if (!list.IsLoaded || list.ItemsPanelRoot is not Panel panel) return null;
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement { DataContext: TaskCalendarItem item } element) continue;
            try
            {
                var bounds = element.TransformToVisual(scroll).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (bounds.Bottom > 0 && bounds.Top < scroll.ActualHeight) return new(item.Task.Id, bounds.Top);
            }
            catch (ArgumentException) { return null; }
        }
        return null;
    }

    internal static void RestoreTask(ListView list, ScrollViewer? scroll, TaskViewport viewport)
    {
        if (!list.IsLoaded || scroll is null) return;
        TaskCalendarItem? expected = null;
        foreach (var row in list.Items)
            if (row is TaskCalendarItem item && item.Task.Id == viewport.TaskId) { expected = item; break; }
        if (expected is null) return;
        list.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
        list.UpdateLayout();
        if (list.ContainerFromItem(expected) is FrameworkElement element)
        {
            var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
            scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y - viewport.Offset), null, disableAnimation: true);
        }
    }

    internal static void RestoreFirstTask(ListView list, ScrollViewer? scroll)
    {
        if (list.Items.Count == 0) return;
        var expected = list.Items[0];
        list.DispatcherQueue.TryEnqueueObserved(() =>
        {
            // A queued layout update must not move a replacement account/query's viewport.
            if (!list.IsLoaded || list.Items.Count == 0 || !ReferenceEquals(list.Items[0], expected)) return;
            list.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
            list.UpdateLayout();
            if (scroll is not null && list.ContainerFromItem(expected) is FrameworkElement element)
            {
                var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
                scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y), null, disableAnimation: true);
            }
        });
    }
}
