using System;
using System.Collections.Generic;
using KanbanTasker.Presentation.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Helpers;

internal static class ListItemViewport
{
    internal static int? FirstVisible(DependencyObject root, ScrollViewer scroll)
        => Capture(root, scroll)?.Id;

    internal static DiscoveryViewportBookmark? Capture(DependencyObject root, ScrollViewer scroll)
    {
        int? id = null;
        var top = double.PositiveInfinity;
        foreach (var element in Cards(root))
        {
            try
            {
                var bounds = element.TransformToVisual(scroll).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (bounds.Bottom <= 0 || bounds.Top >= scroll.ActualHeight || bounds.Top >= top) continue;
                id = ((ListItemCard)element.DataContext).Item.Id;
                top = bounds.Top;
            }
            catch (ArgumentException) { return null; }
        }
        return id.HasValue ? new(id.Value, top) : null;
    }

    internal static void Restore(FrameworkElement root, ScrollViewer scroll, ListItemCard expected, Func<bool> ownsWindow,
        double top = 0)
        => root.DispatcherQueue.TryEnqueueObserved(() => RestoreNow(root, scroll, expected, ownsWindow, top));

    internal static void RestoreNow(FrameworkElement root, ScrollViewer scroll, ListItemCard expected,
        Func<bool> ownsWindow, double top = 0)
    {
        if (!root.IsLoaded || !ownsWindow()) return;

        root.UpdateLayout();
        foreach (var element in Cards(root))
        {
            if (!ReferenceEquals(element.DataContext, expected)) continue;

            var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
            scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y - top), null, disableAnimation: true);
            return;
        }
    }

    private static IEnumerable<FrameworkElement> Cards(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement { DataContext: ListItemCard } element)
                yield return element;
            else
                foreach (var descendant in Cards(child)) yield return descendant;
        }
    }
}
