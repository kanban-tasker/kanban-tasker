using System.Linq;
using System.Windows.Input;
using System.Collections.Specialized;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanBoardControl
{
    private readonly QueuedViewportRestore _horizontalRestore = new();
    private bool _taskAdmissionLayoutQueued;

    internal void QueueTaskReadAdmissionAfterLayout()
    {
        if (!IsLoaded || _taskAdmissionLayoutQueued)
            return;

        // Prepared/Loaded can precede arrangement. Admit the actual visible columns
        // once geometry settles, even when the user never scrolls the board.
        _taskAdmissionLayoutQueued = true;
        LayoutUpdated += TaskAdmission_LayoutUpdated;
    }

    private void TaskAdmission_LayoutUpdated(object? sender, object args)
    {
        CancelTaskReadAdmissionAfterLayout();

        if (IsLoaded)
            RefreshTaskReadAdmission();
    }

    private void CancelTaskReadAdmissionAfterLayout()
    {
        LayoutUpdated -= TaskAdmission_LayoutUpdated;
        _taskAdmissionLayoutQueued = false;
    }

    internal double HorizontalViewportOffset => BoardScrollViewer.HorizontalOffset;

    internal void RestoreHorizontalViewport(double offset) => BoardScrollViewer.ChangeView(offset, null, null, disableAnimation: true);

    public static readonly DependencyProperty LoadPreviousColumnsCommandProperty = DependencyProperty.Register(
        nameof(LoadPreviousColumnsCommand), typeof(ICommand), typeof(KanbanBoardControl), new PropertyMetadata(null));

    public ICommand? LoadPreviousColumnsCommand
    {
        get => (ICommand?)GetValue(LoadPreviousColumnsCommandProperty);
        set => SetValue(LoadPreviousColumnsCommandProperty, value);
    }

    private void HeaderWindowChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!IsLoaded || !ReferenceEquals(sender, _headerWindowSource)
            || !ReferenceEquals(sender, ColumnsSource))
            return;

        if (ColumnsSource?.Any(column => column.UsesBoundedHeaderWindow) != true)
            return;

        _horizontalRestore.Queue(callback => DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
        {
            if (!IsLoaded)
                return;

            if (ColumnsSource?.FirstOrDefault(column => column.IsViewportAnchor && column.UsesBoundedHeaderWindow) is not { } anchor)
                return;

            var index = ColumnsSource.IndexOf(anchor);
            BoardScrollViewer.UpdateLayout();

            if (ColumnsRepeater.GetOrCreateElement(index) is not FrameworkElement element)
                return;

            BoardScrollViewer.UpdateLayout();

            var left = element.TransformToVisual(BoardScrollViewer).TransformPoint(new Point()).X;
            BoardScrollViewer.ChangeView(System.Math.Max(0, BoardScrollViewer.HorizontalOffset + left + anchor.HorizontalViewportOffset),
                null, null, disableAnimation: true);
            RefreshPreparedColumns();
        });
    }

    public static readonly DependencyProperty LoadMoreColumnsCommandProperty = DependencyProperty.Register(
        nameof(LoadMoreColumnsCommand), typeof(ICommand), typeof(KanbanBoardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty HasColumnPagingErrorProperty = DependencyProperty.Register(
        nameof(HasColumnPagingError), typeof(bool), typeof(KanbanBoardControl), new PropertyMetadata(false));

    public ICommand? LoadMoreColumnsCommand
    {
        get => (ICommand?)GetValue(LoadMoreColumnsCommandProperty);
        set => SetValue(LoadMoreColumnsCommandProperty, value);
    }

    public bool HasColumnPagingError
    {
        get => (bool)GetValue(HasColumnPagingErrorProperty);
        set => SetValue(HasColumnPagingErrorProperty, value);
    }

    private void BoardScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        RefreshTaskReadAdmission();
    }

    internal void RefreshTaskReadAdmission()
    {
        if (_horizontalRestore.IsQueued || ColumnsSource is null || ColumnsSource.Any(column => column.IsViewportAnchor && column.IsViewportRestorePending))
            return;

        var visible = Enumerable.Range(0, ColumnsSource.Count)
            .Select(index => ColumnsRepeater.TryGetElement(index) as KanbanColumnControl)
            .Where(control => control is { IsLoaded: true })
            .Select(control => new { control!.Column, Left = control.TransformToVisual(BoardScrollViewer).TransformPoint(new Point()).X, control.ActualWidth })
            .Where(row => row.Left + row.ActualWidth > 0 && row.Left < BoardScrollViewer.ViewportWidth)
            .OrderBy(row => row.Left).ToArray();

        if (visible.Length == 0 || visible[0].Column is not { } firstColumn)
            return;

        var first = visible[0];

        foreach (var column in ColumnsSource)
        {
            column.IsViewportAnchor = ReferenceEquals(column, firstColumn);
            column.SetTaskReadAdmission(visible.Any(row => ReferenceEquals(row.Column, column)));
        }

        firstColumn.HorizontalViewportOffset = -first.Left;
    }
}
