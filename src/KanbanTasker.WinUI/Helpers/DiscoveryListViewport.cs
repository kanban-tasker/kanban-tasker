using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Helpers;

internal sealed record DiscoveryViewportBookmark(int Id, double Top);

internal static class DiscoveryListViewport
{
    internal static int? FirstVisible<T>(DependencyObject? panel, ScrollViewer scroll, Func<T, int> identity)
        => Capture(panel, scroll, identity)?.Id;

    internal static DiscoveryViewportBookmark? Capture<T>(DependencyObject? panel, ScrollViewer scroll, Func<T, int> identity)
    {
        if (panel is null) return null;
        int? visibleId = null;
        var top = double.PositiveInfinity;
        var left = double.PositiveInfinity;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(panel); index++)
        {
            if (VisualTreeHelper.GetChild(panel, index) is not FrameworkElement { DataContext: T item } element) continue;
            try
            {
                var bounds = element.TransformToVisual(scroll).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (bounds.Bottom <= 0 || bounds.Top >= scroll.ActualHeight) continue;
                if (bounds.Top < top || bounds.Top == top && bounds.Left < left)
                {
                    visibleId = identity(item);
                    top = bounds.Top;
                    left = bounds.Left;
                }
            }
            catch (ArgumentException) { return null; }
        }
        return visibleId is int id ? new(id, top) : null;
    }

    internal static void Restore(ItemsRepeater repeater, ScrollViewer scroll, int index,
        object expected, double top, Func<bool> ownsWindow, Action completed)
    {
        if (!repeater.DispatcherQueue.TryEnqueueObserved(() =>
        {
            try
            {
                if (!repeater.IsLoaded || !ownsWindow() || index < 0
                    || repeater.ItemsSourceView is not { } source || index >= source.Count) return;
                var element = repeater.GetOrCreateElement(index) as FrameworkElement;
                repeater.UpdateLayout();
                if (element is not null && ReferenceEquals(element.DataContext, expected) && ownsWindow())
                    Align(element, scroll, top);
            }
            catch (ArgumentException) { }
            finally { completed(); }
        })) completed();
    }

    internal static void Restore(ListViewBase list, ScrollViewer? scroll, object expected,
        double top, Func<bool> ownsWindow, Action completed)
    {
        if (!list.DispatcherQueue.TryEnqueueObserved(() =>
        {
            try
            {
                RestoreNow(list, scroll, expected, top, ownsWindow);
            }
            catch (ArgumentException) { }
            finally { completed(); }
        })) completed();
    }

    internal static void RestoreNow(ListViewBase list, ScrollViewer? scroll, object expected,
        double top, Func<bool> ownsWindow)
    {
        if (!list.IsLoaded || !ownsWindow() || !list.Items.Contains(expected)) return;

        list.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
        list.UpdateLayout();
        if (ownsWindow()) Align(list.ContainerFromItem(expected) as FrameworkElement, scroll, top);
    }

    internal static void RestoreFirst(ListViewBase list, ScrollViewer? scroll, Func<bool> ownsWindow)
    {
        if (list.Items.Count == 0) return;
        var expected = list.Items[0];
        list.DispatcherQueue.TryEnqueueObserved(() =>
        {
            if (!list.IsLoaded || !ownsWindow() || list.Items.Count == 0 || !ReferenceEquals(list.Items[0], expected)) return;
            list.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
            list.UpdateLayout();
            Align(list.ContainerFromItem(expected) as FrameworkElement, scroll);
        });
    }

    internal static void RestoreFirst(ItemsRepeater repeater, ScrollViewer scroll, object expected, Func<bool> ownsWindow)
    {
        repeater.DispatcherQueue.TryEnqueueObserved(() =>
        {
            if (!repeater.IsLoaded || !ownsWindow()) return;
            scroll.ChangeView(null, 0, null, disableAnimation: true);
            repeater.UpdateLayout();
            if (repeater.TryGetElement(0) is FrameworkElement element && ReferenceEquals(element.DataContext, expected))
                Align(element, scroll);
        });
    }

    private static void Align(FrameworkElement? element, ScrollViewer? scroll, double top = 0)
    {
        if (element is null || scroll is null || !element.IsLoaded || !scroll.IsLoaded
            || element.XamlRoot != scroll.XamlRoot) return;
        var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
        scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y - top), null, disableAnimation: true);
    }
}
