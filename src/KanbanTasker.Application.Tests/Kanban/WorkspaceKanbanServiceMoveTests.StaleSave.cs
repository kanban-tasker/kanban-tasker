using KanbanTasker.Application.Kanban;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task SaveTaskAsync_StoredMicrosecondPrecisionDoesNotRejectFreshLocationIntent(
        int elapsedMicroseconds, bool conflictExpected)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var id = (await fixture.GetTaskByTitleAsync("A1")).Id;
        var task = await subject.SaveTaskAsync(fixture.WorkspaceId,
            (await subject.GetTaskAsync(fixture.WorkspaceId, id))!);
        var storedTicks = task.UpdatedAt!.Value.UtcTicks / 10 * 10;
        task.UpdatedAt = new DateTimeOffset(storedTicks + 9, TimeSpan.Zero);
        await fixture.SetTaskUpdatedAtAsync(id,
            new DateTimeOffset(storedTicks + elapsedMicroseconds * 10, TimeSpan.Zero));
        task.Category = "B";

        if (conflictExpected)
        {
            var error = await Assert.ThrowsAsync<KanbanOperationException>(() =>
                subject.SaveTaskAsync(fixture.WorkspaceId, task));
            Assert.Equal(KanbanOperationException.TaskMoveConflict, error.Code);
        }
        else
        {
            Assert.Equal("B", (await subject.SaveTaskAsync(fixture.WorkspaceId, task)).Category);
        }
    }

    [Fact]
    public async Task SaveTaskAsync_StaleContentEditCannotUndoAcknowledgedColumnMove()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var id = (await fixture.GetTaskByTitleAsync("A1")).Id;
        var loaded = (await subject.GetTaskAsync(fixture.WorkspaceId, id))!;
        var stale = await subject.SaveTaskAsync(fixture.WorkspaceId, loaded);
        Assert.NotNull(stale.UpdatedAt);

        var moved = await subject.MoveTaskAsync(fixture.WorkspaceId, id,
            new MoveTaskRequestDto { Category = "B" });
        Assert.Equal("B", moved.Task.Category);
        stale.Description = "Content edited from the earlier column snapshot";

        var error = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.SaveTaskAsync(fixture.WorkspaceId, stale));
        Assert.Equal(KanbanOperationException.TaskMoveConflict, error.Code);

        var current = await subject.GetTaskAsync(fixture.WorkspaceId, id);
        Assert.NotNull(current);
        Assert.Equal("B", current!.Category);
        Assert.Equal(moved.Task.PositionKey, current.PositionKey);
        Assert.Equal(moved.Task.Description, current.Description);
    }

    [Fact]
    public async Task SaveTaskAsync_StaleSameLocationContentPreservesAcknowledgedReorder()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var id = (await fixture.GetTaskByTitleAsync("A1")).Id;
        var stale = await subject.SaveTaskAsync(fixture.WorkspaceId,
            (await subject.GetTaskAsync(fixture.WorkspaceId, id))!);
        var tail = await fixture.GetTaskByTitleAsync("A3");
        var moved = await subject.MoveTaskAsync(fixture.WorkspaceId, id,
            new MoveTaskRequestDto { Category = "A", AfterTaskId = tail.Id });
        stale.Description = "Same-location content remains compatible";

        var saved = await subject.SaveTaskAsync(fixture.WorkspaceId, stale);

        Assert.Equal("A", saved.Category);
        Assert.Equal(moved.Task.PositionKey, saved.PositionKey);
        Assert.Equal(stale.Description, saved.Description);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveTaskAsync_FreshAndNullLegacyLocationIntentRemainSupported(bool legacy)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var id = (await fixture.GetTaskByTitleAsync("A1")).Id;
        var task = await subject.SaveTaskAsync(fixture.WorkspaceId,
            (await subject.GetTaskAsync(fixture.WorkspaceId, id))!);
        Assert.NotNull(task.UpdatedAt);
        task.Category = "B";
        if (legacy)
        {
            await subject.MoveTaskAsync(fixture.WorkspaceId, id,
                new MoveTaskRequestDto { Category = "A" });
            task.UpdatedAt = null;
        }

        var saved = await subject.SaveTaskAsync(fixture.WorkspaceId, task);

        Assert.Equal("B", saved.Category);
        Assert.Contains("A1", await fixture.GetColumnTitlesAsync("B"));
        Assert.DoesNotContain("A1", await fixture.GetColumnTitlesAsync("A"));
    }

    [Fact]
    public async Task SaveTaskAsync_StaleBoardIntentCannotOverrideAcknowledgedMove()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var destinationBoardId = await fixture.AddDestinationBoardAsync();
        var subject = fixture.CreateSubject();
        var id = (await fixture.GetTaskByTitleAsync("A1")).Id;
        var stale = await subject.SaveTaskAsync(fixture.WorkspaceId,
            (await subject.GetTaskAsync(fixture.WorkspaceId, id))!);
        Assert.NotNull(stale.UpdatedAt);
        var moved = await subject.MoveTaskAsync(fixture.WorkspaceId, id,
            new MoveTaskRequestDto { Category = "B" });
        stale.BoardId = destinationBoardId;
        stale.Category = "Done";

        var error = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.SaveTaskAsync(fixture.WorkspaceId, stale));

        Assert.Equal(KanbanOperationException.TaskMoveConflict, error.Code);
        var current = (await subject.GetTaskAsync(fixture.WorkspaceId, id))!;
        Assert.Equal(fixture.BoardId, current.BoardId);
        Assert.Equal("B", current.Category);
        Assert.Equal(moved.Task.PositionKey, current.PositionKey);
        Assert.DoesNotContain("A1", await fixture.GetBoardColumnTitlesAsync(destinationBoardId, "Done"));
    }
}
