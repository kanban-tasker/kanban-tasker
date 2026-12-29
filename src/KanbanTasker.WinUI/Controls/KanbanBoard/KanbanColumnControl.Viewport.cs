using System;
using System.ComponentModel;
using System.Linq;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanColumnControl
{
    private readonly QueuedViewportRestore _verticalRestore = new();

    private void ObserveViewportIntent()
    {
        _verticalRestore.ObserveUserIntent();

        if (Column is { } column)
            column.IsViewportRestorePending = false;

        ResetLoadingIndicator();
        UpdateLoadingIndicator();
    }

    private void AttachViewportColumn()
    {
        if (Column is not { } column)
            return;

        column.PropertyChanged -= ColumnViewportChanged;
        column.PropertyChanged += ColumnViewportChanged;
        UpdateLoadingIndicator();

        if (column.IsViewportRestorePending)
            ColumnViewportChanged(column, new(nameof(KanbanBoardColumn.ViewportRestoreVersion)));
    }

    private void ChangeViewportColumn(KanbanBoardColumn? previous, KanbanBoardColumn? current)
    {
        ClearLocalDragPreview();
        _verticalRestore.ObserveUserIntent();
        ResetLoadingIndicator();

        if (previous is not null)
            previous.PropertyChanged -= ColumnViewportChanged;

        // Recycled controls may already be loaded when binding a new model. Its
        // restore notification can predate this binding, so replay pending state.
        if (current is not null)
            AttachViewportColumn();

        LoadInitialPage();
        UpdateLoadingIndicator();
    }

    private void CaptureViewportTask()
    {
        if (Column is not { } column || !ViewportCapture.CanCapture(IsLoaded, column.IsPaged, column.IsViewportRestorePending))
            return;

        var visible = _realizedCardControls.Where(control => control.Card is not null && control.IsLoaded)
            .Select(control => new { control.Card, Top = control.TransformToVisual(CardsScrollViewer).TransformPoint(new Point()).Y, control.ActualHeight })
            .Where(row => row.Top + row.ActualHeight > 0 && row.Top < CardsScrollViewer.ViewportHeight)
            .OrderBy(row => row.Top).FirstOrDefault();

        if (visible?.Card is not null && int.TryParse(visible.Card.Id, out var taskId))
        {
            column.ViewportTaskId = taskId;
            column.ViewportTaskOffset = Math.Max(0, -visible.Top);
        }
    }

    private void ColumnViewportChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, Column))
        {
            if (args.PropertyName is nameof(KanbanBoardColumn.IsTaskReadAdmitted) or nameof(KanbanBoardColumn.IsKeyboardFocusPinned))
                LoadInitialPage();

            if (args.PropertyName == nameof(KanbanBoardColumn.LoadMoreCommand))
            {
                var observedColumn = Column;
                // Paging publishes while reconciling columns; defer reads until that publication unwinds.
                DispatcherQueue.TryEnqueueObserved(() =>
                {
                    if (ReferenceEquals(Column, observedColumn))
                        LoadInitialPage();
                });
            }

            if (args.PropertyName == nameof(KanbanBoardColumn.IsTaskWindowCurrent))
            {
                if (Column?.IsTaskWindowCurrent != true)
                    FindViewportBoard()?.EndDragPreview();
                RefreshCardMenuTargets();
            }
        }

        if (args.PropertyName == nameof(KanbanBoardColumn.IsLoading) && ReferenceEquals(sender, Column))
            UpdateLoadingIndicator();

        if (args.PropertyName != nameof(KanbanBoardColumn.ViewportRestoreVersion) || sender is not KanbanBoardColumn column)
            return;

        var version = column.ViewportRestoreVersion;
        // A newer structural request replaces the queued request, but fresh input cancels it entirely.
        _verticalRestore.ObserveUserIntent();
        _verticalRestore.Queue(callback => DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
        {
            if (!ReferenceEquals(Column, column) || column.ViewportRestoreVersion != version || !IsLoaded)
                return;

            var board = column.UsesBoundedHeaderWindow ? FindViewportBoard() : null;
            var horizontalOffset = board?.HorizontalViewportOffset;

            if (column.IsViewportAnchor && !column.UsesBoundedHeaderWindow)
                StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, HorizontalAlignmentRatio = 0 });

            CardsScrollViewer.UpdateLayout();

            var anchor = _realizedCardControls.FirstOrDefault(control => control.Card?.Id == column.ViewportTaskId?.ToString());

            if (anchor is null && column.ViewportTaskId is { } taskId)
            {
                var index = column.Cards.ToList().FindIndex(card => card.Id == taskId.ToString());

                if (index >= 0 && CardsRepeater.GetOrCreateElement(index) is FrameworkElement element)
                {
                    element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                    CardsScrollViewer.UpdateLayout();
                    anchor = _realizedCardControls.FirstOrDefault(control => control.Card?.Id == taskId.ToString());
                }
            }

            var anchorTop = anchor?.TransformToVisual(CardsScrollViewer).TransformPoint(new Point()).Y;
            // A retained task that is temporarily unrealized is not an instruction to reset the column.
            // A null task identity is reserved for an explicit board-start restoration.
            if (anchorTop.HasValue || column.ViewportTaskId is null)
            {
                var offset = anchorTop.HasValue ? CardsScrollViewer.VerticalOffset + anchorTop.Value + column.ViewportTaskOffset : 0;
                CardsScrollViewer.ChangeView(null, Math.Max(0, offset), null, disableAnimation: true);
            }

            column.IsViewportRestorePending = false;
            // Task BringIntoView can bubble through the nested scroll viewers.
            // Restore only the horizontal axis; the independent task offset remains intact.
            if (horizontalOffset.HasValue)
                board!.RestoreHorizontalViewport(horizontalOffset.Value);

            board?.RefreshTaskReadAdmission();
        });
    }

    private KanbanBoardControl? FindViewportBoard()
    {
        DependencyObject? ancestor = this;

        while (ancestor is not null)
        {
            if (ancestor is KanbanBoardControl board)
                return board;

            ancestor = VisualTreeHelper.GetParent(ancestor);
        }

        return null;
    }
}
