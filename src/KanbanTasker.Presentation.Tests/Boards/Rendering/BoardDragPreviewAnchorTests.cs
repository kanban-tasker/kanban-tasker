using KanbanTasker.Presentation.Models.KanbanBoard;
using Xunit;

namespace KanbanTasker.Presentation.Tests.Boards.Rendering;

public sealed class BoardDragPreviewAnchorTests
{
    [Fact]
    public void PrependingDoesNotRetargetTheCachedNumericSlot()
    {
        var anchor = BoardDragPreviewAnchor.Capture(["51", "52"], 0);
        Assert.Equal(2, anchor.Resolve(["49", "50", "51", "52"]));
    }

    [Fact]
    public void EvictingAnEarlierPrefixRetainsTheSameNeighbors()
    {
        var anchor = BoardDragPreviewAnchor.Capture(["1", "2", "3", "4"], 3);
        Assert.Equal(1, anchor.Resolve(["3", "4", "5"]));
    }

    [Fact]
    public void ChangedOrMissingNeighborsInvalidateRatherThanRetarget()
    {
        var anchor = BoardDragPreviewAnchor.Capture(["1", "2", "3"], 2);
        Assert.Null(anchor.Resolve(["1", "2", "4", "3"]));
        Assert.Null(anchor.Resolve(["1", "2"]));
        Assert.Null(anchor.Resolve(["3"]));
    }

    [Fact]
    public void TailAndEmptySlotsCannotIgnoreNewlyArrivedRows()
    {
        var tail = BoardDragPreviewAnchor.Capture(["1", "2"], 2);
        Assert.Equal(2, tail.Resolve(["1", "2"]));
        Assert.Null(tail.Resolve(["1", "2", "3"]));
        var empty = BoardDragPreviewAnchor.Capture([], 0);
        Assert.Equal(0, empty.Resolve([]));
        Assert.Null(empty.Resolve(["1"]));
    }

    [Fact]
    public void SameColumnSourceNeighborsRetainNoOpPosition()
    {
        var anchor = BoardDragPreviewAnchor.Capture(["1", "2", "3"], 2);
        Assert.Equal(2, anchor.Resolve(["1", "2", "3"]));
        Assert.True(BoardDragPreviewGeometry.IsNoOp(1, anchor.Resolve(["1", "2", "3"])!.Value));
    }
}
