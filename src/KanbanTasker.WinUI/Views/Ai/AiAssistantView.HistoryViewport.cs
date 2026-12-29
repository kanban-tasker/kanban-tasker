using System;
using System.Collections.Generic;
using System.Linq;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Views;

public sealed partial class AiAssistantView
{
    private readonly Dictionary<ListView, AiHistoryViewport> _conversationViewports = [];
    private readonly Dictionary<ListView, AiHistoryViewport> _messageViewports = [];

    private void AttachHistoryViewport(ListView list, ScrollViewer scroll, bool conversations)
    {
        var viewports = conversations ? _conversationViewports : _messageViewports;

        if (viewports.ContainsKey(list))
            return;

        var viewport = new AiHistoryViewport(list, scroll,
            row => conversations ? (row as AiConversationSummaryDto)?.Id : (row as AiChatMessageItem)?.ConversationMessageId,
            () => conversations ? ViewModel.VisibleConversationId : ViewModel.VisibleMessageId,
            (first, visible) =>
            {
                if (conversations)
                    ViewModel.ObserveConversationViewport(first, visible, ViewModel.ConversationWindowGeneration);
                else
                    ViewModel.ObserveMessageViewport(first, visible, ViewModel.MessageWindowGeneration);
            });
        viewports.Add(list, viewport);
        viewport.Loaded();
        IncrementalScroll.SetCommand(scroll, conversations ? ViewModel.LoadMoreConversationsCommand : ViewModel.LoadNewerMessagesCommand);
        IncrementalScroll.SetPreviousCommand(scroll, conversations ? ViewModel.LoadPreviousConversationsCommand : ViewModel.LoadOlderMessagesCommand);
        scroll.SetBinding(IncrementalScroll.HasErrorProperty, new Binding
        {
            Source = conversations ? (object)ViewModel.ConversationPages : ViewModel.MessagePages,
            Path = new PropertyPath("HasError")
        });
    }

    private void CaptureConversationScroll()
    {
        foreach (var viewport in _conversationViewports.Values)
            viewport.Capture();
    }

    private void RestoreConversationScroll()
    {
        var generation = ViewModel.ConversationWindowGeneration;

        foreach (var viewport in _conversationViewports.Values)
            viewport.Restore(() => ViewModel.OwnsConversationWindow(generation));
    }

    private void DetachHistoryViewports()
    {
        foreach (var viewport in _conversationViewports.Values.Concat(_messageViewports.Values))
            viewport.Unloaded();
        _conversationViewports.Clear();
        _messageViewports.Clear();
    }

    /// <summary>Screen-owned Int64 counterpart of the existing real-row queued viewport restore.</summary>
    private sealed class AiHistoryViewport(ListView rows, ScrollViewer scroll, Func<object, long?> identity,
        Func<long?> currentAnchor, Action<long?, IReadOnlySet<long>> observe)
    {
        private readonly QueuedViewportRestore _restore = new();
        private Bookmark? _bookmark;
        private IReadOnlyList<Bookmark> _visible = [];
        private sealed record Bookmark(long Id, double Offset);
        public bool IsRestoring => _restore.IsQueued;

        public void Loaded()
        {
            IncrementalScroll.SetUserIntentObserver(scroll, _restore.ObserveUserIntent);
            scroll.ViewChanged += ViewChanged;
            Capture();
        }

        public void Unloaded()
        {
            _restore.ObserveUserIntent();
            scroll.ViewChanged -= ViewChanged;
            IncrementalScroll.SetCommand(scroll, null);
            IncrementalScroll.SetPreviousCommand(scroll, null);
            IncrementalScroll.SetUserIntentObserver(scroll, static () => { });
            scroll.ClearValue(IncrementalScroll.HasErrorProperty);
            _bookmark = null;
            _visible = [];
        }

        private void ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (!_restore.IsQueued)
                Capture();
        }

        public void Capture()
        {
            if (!rows.IsLoaded || rows.Visibility != Visibility.Visible || rows.ItemsPanelRoot is not Panel panel)
                return;

            var visible = new List<Bookmark>();

            foreach (var element in panel.Children.OfType<FrameworkElement>())
            {
                if (identity(element.DataContext) is not > 0)
                    continue;

                try
                {
                    var bounds = element.TransformToVisual(scroll).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

                    if (bounds.Bottom > 0 && bounds.Top < scroll.ActualHeight)
                        visible.Add(new(identity(element.DataContext)!.Value, bounds.Top));
                }
                catch (ArgumentException) { return; }
            }

            if (visible.Count == 0)
                return;

            _visible = visible;
            _bookmark = visible.MinBy(item => item.Offset);
            observe(_bookmark!.Id, visible.Select(item => item.Id).ToHashSet());
        }

        public void Restore(Func<bool> ownsWindow)
        {
            if (!ownsWindow() || ResolveBookmark() is not { } bookmark)
                return;

            _restore.TryQueue(callback => rows.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!CanRestore(bookmark, ownsWindow))
                    return;

                var expected = rows.Items.Cast<object>().FirstOrDefault(row => identity(row) == bookmark.Id);

                if (expected is null)
                    return;

                rows.ScrollIntoView(expected, ScrollIntoViewAlignment.Leading);
                rows.UpdateLayout();

                if (!CanRestore(bookmark, ownsWindow) || rows.ContainerFromItem(expected) is not FrameworkElement element)
                    return;

                try
                {
                    var y = element.TransformToVisual(scroll).TransformPoint(new Point()).Y;
                    scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + y - bookmark.Offset), null, disableAnimation: true);
                }
                catch (ArgumentException) { }
            });
        }

        private Bookmark? ResolveBookmark()
        {
            if (_bookmark is not { } bookmark || currentAnchor() != bookmark.Id)
                return null;

            var retained = rows.Items.Cast<object>().Select(identity).OfType<long>().ToHashSet();

            if (retained.Contains(bookmark.Id))
                return bookmark;

            var neighbor = _visible.Where(item => retained.Contains(item.Id))
                .MinBy(item => Math.Abs(item.Offset - bookmark.Offset));

            if (neighbor is null)
                return null;

            _bookmark = neighbor;
            observe(neighbor.Id, _visible.Where(item => retained.Contains(item.Id)).Select(item => item.Id).ToHashSet());
            return neighbor;
        }

        private bool CanRestore(Bookmark bookmark, Func<bool> ownsWindow) => rows.IsLoaded && scroll.IsLoaded
            && rows.XamlRoot is not null && rows.XamlRoot == scroll.XamlRoot && ownsWindow()
            && currentAnchor() == bookmark.Id;
    }
}
