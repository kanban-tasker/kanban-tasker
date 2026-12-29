namespace KanbanTasker.Presentation.Models.KanbanBoard;

/// <summary>Visual-only projection using insertion indices in the unchanged source collection.</summary>
public static class BoardDragPreviewGeometry
{
    public static double RowOffset(int rowIndex, int sourceIndex, int? insertionIndex, double extent)
    {
        if (rowIndex == sourceIndex || !double.IsFinite(extent) || extent <= 0)
            return 0;

        var removal = sourceIndex >= 0 && rowIndex > sourceIndex ? extent : 0;
        var insertion = insertionIndex is { } target && rowIndex >= target ? extent : 0;
        return insertion - removal;
    }

    public static double SlotTop(double originalBoundary, int sourceIndex, int insertionIndex, double extent) =>
        originalBoundary - (sourceIndex >= 0 && insertionIndex > sourceIndex ? extent : 0);

    public static bool IsNoOp(int sourceIndex, int insertionIndex) =>
        sourceIndex >= 0 && (insertionIndex == sourceIndex || insertionIndex == sourceIndex + 1);

    public static double HitTop(double originalTop, double previewOffset) =>
        originalTop + previewOffset;
}
