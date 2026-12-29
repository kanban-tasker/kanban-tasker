using KanbanTasker.Presentation.Models.KanbanBoard;
using Xunit;

namespace KanbanTasker.Presentation.Tests.Boards.Rendering;

public sealed class BoardDragPreviewGeometryTests
{
    [Fact]
    public void HitTestingPreservesRowsExposedByTallSourceRemoval()
    {
        Assert.Equal(120, BoardDragPreviewGeometry.HitTop(1320, -1200));
        Assert.Equal(2520, BoardDragPreviewGeometry.HitTop(1320, 1200));
        Assert.Equal(1320, BoardDragPreviewGeometry.HitTop(1320, 0));
    }

    [Fact]
    public void HitTestingUsesTheVisibleDestinationAfterInsertionShift()
    {
        var firstTop = BoardDragPreviewGeometry.HitTop(0, 410);
        var secondTop = BoardDragPreviewGeometry.HitTop(66, 410);
        Assert.InRange(450d, firstTop + 28, secondTop);
    }

    [Theory]
    [InlineData(0, -1, 0, 112)]
    [InlineData(1, -1, 2, 0)]
    [InlineData(2, -1, 2, 112)]
    [InlineData(0, 0, 3, 0)]
    [InlineData(1, 0, 3, -112)]
    [InlineData(2, 0, 3, -112)]
    [InlineData(3, 0, 3, 0)]
    [InlineData(0, 2, 0, 112)]
    [InlineData(1, 2, 0, 112)]
    [InlineData(2, 2, 0, 0)]
    [InlineData(3, 2, 0, 0)]
    [InlineData(1, 0, 0, 0)]
    public void ProjectionDoesNotMoveTheSource(int row, int source, int insertion, double expected) =>
        Assert.Equal(expected, BoardDragPreviewGeometry.RowOffset(row, source, insertion, 112));

    [Fact]
    public void LeavingTheColumnClosesOnlyTheSourceGap()
    {
        Assert.Equal(-112, BoardDragPreviewGeometry.RowOffset(4, 2, null, 112));
        Assert.Equal(0, BoardDragPreviewGeometry.RowOffset(4, -1, null, 112));
        Assert.Equal(0, BoardDragPreviewGeometry.RowOffset(4, -1, 0, double.NaN));
        Assert.Equal(224, BoardDragPreviewGeometry.SlotTop(336, 0, 3, 112));
        Assert.Equal(336, BoardDragPreviewGeometry.SlotTop(336, -1, 3, 112));
    }

    [Fact]
    public void OriginalNeighborsAreNoOpDrops()
    {
        Assert.True(BoardDragPreviewGeometry.IsNoOp(2, 2));
        Assert.True(BoardDragPreviewGeometry.IsNoOp(2, 3));
        Assert.False(BoardDragPreviewGeometry.IsNoOp(2, 4));
        Assert.False(BoardDragPreviewGeometry.IsNoOp(-1, 0));
    }
}
