using System;
using System.Linq;
using KanbanTasker.Presentation.Models.KanbanBoard;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanColumnControl
{
    private BoardDragPreview? _preview;
    private double _placeholderTop;
    private double? _normalCacheLength;

    internal KanbanBoardControl? BeginCardDrag(string taskId, double extent)
    {
        var board = FindViewportBoard();
        if (Column is { } column)
            board?.BeginDragPreview(column, taskId, extent);
        return board;
    }

    private bool CanAcceptPreview(DragEventArgs args) => CanDragCards
        && Column is { IsReadOnlyUnassigned: false, IsCollapsed: false }
        && FindViewportBoard()?.DragPreview is { } preview
        && args.DataView.Properties.TryGetValue(DragFormat, out var taskId)
        && taskId?.ToString() == preview.TaskId;

    internal void RenderDragPreview(BoardDragPreview? preview)
    {
        _preview = preview;
        var sourceIndex = PreviewSourceIndex();
        var targetIndex = preview is not null && ReferenceEquals(preview.Target, Column) ? preview.TargetIndex : null;
        var extent = preview?.Extent ?? 0;
        UpdatePreviewRealization(preview is not null, extent);

        foreach (var card in _realizedCardControls.ToArray())
        {
            var index = card.Card is null ? -1 : Column?.Cards.IndexOf(card.Card) ?? -1;
            card.SetDragPreview(index < 0 ? 0 : BoardDragPreviewGeometry.RowOffset(index, sourceIndex, targetIndex, extent),
                preview is not null && card.Card?.Id == preview.TaskId, animate: preview is not null);
        }

        // Reserve only additional destination space. Keep native virtualization measurements
        // and the original source element alive throughout the OS drag gesture.
        CardsRepeater.Margin = new Thickness(0, 0, 0, targetIndex is not null && sourceIndex < 0 ? extent : 0);
        DropIndicator.Visibility = targetIndex is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyDropLabel.Opacity = targetIndex is null ? 1 : 0;
        if (targetIndex is not { } insertion || preview is null)
            return;

        DropIndicator.Height = Math.Max(1, extent - 12);
        PositionDragPlaceholder(insertion, sourceIndex, extent);
    }

    private int PreviewSourceIndex() => _preview is null || !ReferenceEquals(_preview.Source, Column)
        ? -1 : Column!.Cards.ToList().FindIndex(card => card.Id == _preview.TaskId);

    private void PositionDragPlaceholder(int insertion, int sourceIndex, double extent)
    {
        var next = GetCardElement(insertion);
        var previous = GetCardElement(insertion - 1);
        if (next is null && previous is null && Column?.Cards.Count > 0)
        {
            DropIndicator.Visibility = Visibility.Collapsed;
            return;
        }
        var boundary = next is not null ? GetCardBoundsInHost(next).Top
            : previous is not null ? GetCardBoundsInHost(previous).DropAfterY : 0;
        _placeholderTop = BoardDragPreviewGeometry.SlotTop(boundary, sourceIndex, insertion, extent);
        DropIndicatorTransform.Y = _placeholderTop;
    }

    private bool PointerInPlaceholder(Point point) => DropIndicator.Visibility == Visibility.Visible
        && point.X >= 0 && point.X <= CardsDropSurface.ActualWidth - 16
        && point.Y >= 0 && point.Y <= CardsDropSurface.ActualHeight
        && point.Y >= _placeholderTop && point.Y <= _placeholderTop + DropIndicator.Height;

    private void ClearLocalDragPreview()
    {
        _preview = null;
        UpdatePreviewRealization(false, 0);
        foreach (var card in _realizedCardControls)
            card.SetDragPreview(0, false, animate: false);

        CardsRepeater.Margin = new Thickness(0);
        DropIndicator.Visibility = Visibility.Collapsed;
        EmptyDropLabel.Opacity = 1;
    }

    private void UpdatePreviewRealization(bool active, double extent)
    {
        if (active)
        {
            _normalCacheLength ??= CardsRepeater.VerticalCacheLength;
            // Translated rows can become visible beyond the ordinary layout viewport.
            CardsRepeater.VerticalCacheLength = _normalCacheLength.Value
                + 2 * extent / Math.Max(1, CardsScrollViewer.ViewportHeight);
        }
        else if (_normalCacheLength is { } normal)
        {
            CardsRepeater.VerticalCacheLength = normal;
            _normalCacheLength = null;
        }
    }
}
