using KanbanTasker.Application.Kanban;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveAfterLoadedTail_UsesActualNextNeighbor(bool tightPositions)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync(tightPositions: tightPositions);
        var moved = await fixture.GetTaskByTitleAsync("B0");
        var visibleTail = await fixture.GetTaskByTitleAsync("A1");

        await fixture.CreateSubject().MoveTaskAsync(fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto
        {
            Category = "A", AfterTaskId = visibleTail.Id
        });

        Assert.Equal(["A0", "A1", "B0", "A2", "A3"], await fixture.GetColumnTitlesAsync("A"));
        await fixture.AssertStrictlyIncreasingPositionKeysAsync("A");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveBeforeLoadedHead_UsesActualPreviousNeighbor(bool tightPositions)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync(tightPositions: tightPositions);
        var moved = await fixture.GetTaskByTitleAsync("B0");
        var visibleHead = await fixture.GetTaskByTitleAsync("A2");

        await fixture.CreateSubject().MoveTaskAsync(fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto
        {
            Category = "A", BeforeTaskId = visibleHead.Id
        });

        Assert.Equal(["A0", "A1", "B0", "A2", "A3"], await fixture.GetColumnTitlesAsync("A"));
        await fixture.AssertStrictlyIncreasingPositionKeysAsync("A");
    }

    [Fact]
    public async Task NonAdjacentVisibleNeighbors_AreRejectedWithoutMovingTask()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var moved = await fixture.GetTaskByTitleAsync("B0");
        var before = await fixture.GetTaskByTitleAsync("A2");
        var after = await fixture.GetTaskByTitleAsync("A0");
        await Assert.ThrowsAsync<KanbanOperationException>(() => fixture.CreateSubject().MoveTaskAsync(
            fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto
            {
                Category = "A", BeforeTaskId = before.Id, AfterTaskId = after.Id
            }));

        Assert.Equal(["A0", "A1", "A2", "A3"], await fixture.GetColumnTitlesAsync("A"));
        Assert.Equal(["B0", "B1"], await fixture.GetColumnTitlesAsync("B"));
    }

    [Fact]
    public async Task MissingTargetColumn_IsRejectedWithoutOrphaningTask()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var moved = await fixture.GetTaskByTitleAsync("B0");
        var error = await Assert.ThrowsAsync<KanbanOperationException>(() => fixture.CreateSubject().MoveTaskAsync(
            fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto { Category = "Missing" }));
        Assert.Equal(KanbanOperationException.TaskColumnNotFound, error.Code);
        Assert.Equal(["B0", "B1"], await fixture.GetColumnTitlesAsync("B"));
    }
}
