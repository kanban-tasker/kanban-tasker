using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Helpers;

/// <summary>Preserve a realized child-row position without overriding newer input.</summary>
internal sealed class ReversibleListViewport(ListView rows, Func<object, int?> identity,
    Func<int?> currentAnchor, Action<int> capture, Func<bool> isCurrent)
{
    private ScrollViewer? _scroll;
    private readonly QueuedViewportRestore _restore = new();
    private Viewport? _viewport;
    private sealed record Viewport(int Id, double Offset);

    public void Loaded()
    {
        Unloaded();
        _scroll = FindScrollViewer(rows);
        IncrementalScroll.SetUserIntentObserver(rows, _restore.ObserveUserIntent);
        if (_scroll is not null) _scroll.ViewChanged += ViewChanged;
    }

    public void Unloaded()
    {
        _restore.ObserveUserIntent();
        if (_scroll is not null) _scroll.ViewChanged -= ViewChanged;
        _scroll = null;
        _viewport = null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
        return null;
    }

    private void ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (_scroll is not { } scroll || _restore.IsQueued || !isCurrent()
            || rows.ItemsPanelRoot is not Panel panel) return;
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement element || identity(element.DataContext) is not int id || id <= 0) continue;
            try
            {
                var bounds = element.TransformToVisual(scroll)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (bounds.Bottom <= 0 || bounds.Top >= scroll.ActualHeight) continue;
                _viewport = new(id, bounds.Top);
                capture(id);
                return;
            }
            catch (ArgumentException) { return; }
        }
    }

    public void WindowChanged(Func<bool> ownsWindow, bool startAtFirstRow = false)
    {
        if (startAtFirstRow)
        {
            _restore.TryQueue(callback => rows.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!rows.IsLoaded || !isCurrent() || !ownsWindow() || currentAnchor() is not null || rows.Items.Count == 0) return;
                rows.ScrollIntoView(rows.Items[0], ScrollIntoViewAlignment.Leading);
            });
            return;
        }
        if (_viewport is not { } viewport || currentAnchor() != viewport.Id) return;
        _restore.TryQueue(callback => rows.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
        {
            if (_scroll is not { } scroll || !CanRestore(scroll, viewport, ownsWindow)) return;
            var expected = rows.Items.Cast<object>().FirstOrDefault(row => identity(row) == viewport.Id);
            if (expected is null) return;
            rows.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
            rows.UpdateLayout();
            if (!CanRestore(scroll, viewport, ownsWindow)
                || rows.ContainerFromItem(expected) is not FrameworkElement { IsLoaded: true } element
                || element.XamlRoot != rows.XamlRoot) return;
            try
            {
                var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
                scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y - viewport.Offset), null, disableAnimation: true);
            }
            catch (ArgumentException) { /* Layout detached the realized row; retain the current viewport. */ }
        });
    }

    private bool CanRestore(ScrollViewer scroll, Viewport viewport, Func<bool> ownsWindow) =>
        rows.IsLoaded && scroll.IsLoaded && rows.XamlRoot is not null
        && rows.XamlRoot == scroll.XamlRoot && ReferenceEquals(_scroll, scroll)
        && isCurrent() && ownsWindow() && currentAnchor() == viewport.Id;
}
