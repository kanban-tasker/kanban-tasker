using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Fact]
    public async Task ColumnRenameUpdatesUnloadedAndArchivedTasksWithoutClientEnumeration()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var service = fixture.CreateSubject();
        var existing = (await service.GetTasksAsync(new TaskSearchOptions { BoardId = fixture.BoardId, IncludeArchived = true }))
            .Count(task => task.Category == "A");
        for (var index = 0; index < 105; index++)
            await service.SaveTaskAsync(new TaskDto
            {
                BoardId = fixture.BoardId, Category = "A", Title = $"Beyond first page {index}",
                IsArchived = index % 2 == 0, RecurrenceTargetColumn = "A", RecurrenceKind = "Daily"
            });

        var column = Assert.Single(await service.GetColumnsAsync(fixture.BoardId), item => item.ColumnName == "A");
        column.ColumnName = "Renamed";
        await service.SaveColumnAsync(column);

        var tasks = await service.GetTasksAsync(new TaskSearchOptions { BoardId = fixture.BoardId, IncludeArchived = true });
        Assert.DoesNotContain(tasks, item => item.Category == "A" || item.RecurrenceTargetColumn == "A");
        Assert.Equal(existing + 105, tasks.Count(item => item.Category == "Renamed"));
        Assert.Equal(105, tasks.Count(item => item.RecurrenceTargetColumn == "Renamed"));
        Assert.Contains(tasks, item => item.Category == "B");
    }

    [Fact]
    public async Task ColumnRenameRejectsAnotherWorkspaceBoardBeforeChangingItsRows()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var service = fixture.CreateSubject();
        var column = Assert.Single(await service.GetColumnsAsync(fixture.BoardId), item => item.ColumnName == "A");
        column.BoardId = int.MaxValue;
        column.ColumnName = "Not allowed";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SaveColumnAsync(column));
        Assert.Contains(await service.GetColumnsAsync(fixture.BoardId), item => item.ColumnName == "A");
    }
}
