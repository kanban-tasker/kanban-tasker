using System;
using System.Linq;
using KanbanTasker.Presentation.Models.KanbanBoard;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanBoardControl
{
    internal BoardDragPreview? DragPreview { get; private set; }

    internal void BeginDragPreview(KanbanBoardColumn source, string taskId, double extent)
    {
        EndDragPreview();
        if (!CanDragCards || !double.IsFinite(extent) || extent <= 12)
            return;

        var index = source.Cards.ToList().FindIndex(card => card.Id == taskId);
        if (index < 0) return;
        DragPreview = new(source, taskId, extent, source,
            BoardDragPreviewAnchor.Capture(source.Cards.Select(card => card.Id).ToArray(), index));
        // Let WinUI capture the native drag image before hiding its source.
        // The first DragOver publishes the visual projection.
    }

    internal void TargetDragPreview(KanbanBoardColumn? target, int index = -1)
    {
        if (DragPreview is not { } preview)
            return;

        var anchor = target is not null && index >= 0 && index <= target.Cards.Count
            ? BoardDragPreviewAnchor.Capture(target.Cards.Select(card => card.Id).ToArray(), index) : null;
        DragPreview = preview with { Target = target, Anchor = anchor };
        RefreshDragPreview();
    }

    internal void EndDragPreview()
    {
        if (DragPreview is null)
            return;

        DragPreview = null;
        RefreshDragPreview();
    }

    private void RefreshDragPreview()
    {
        if (ColumnsSource is null)
            return;

        for (var index = 0; index < ColumnsSource.Count; index++)
        {
            if (ColumnsRepeater.TryGetElement(index) is KanbanColumnControl column)
                column.RenderDragPreview(DragPreview);
        }
    }
}

internal sealed record BoardDragPreview(
    KanbanBoardColumn Source, string TaskId, double Extent, KanbanBoardColumn? Target, BoardDragPreviewAnchor? Anchor)
{
    internal int? TargetIndex => Target is null ? null : Anchor?.Resolve(Target.Cards.Select(card => card.Id).ToArray());
}
