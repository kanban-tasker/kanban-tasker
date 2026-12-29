using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchTasks_ReturnsBoundedResultsAndCanFindOffPageTask(bool scoped)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.SeedAiReadCollectionsAsync(1000, 200);
        var executor = fixture.CreateAiExecutor();
        var first = await executor.ExecuteAsync(new AiToolCall("search_tasks", JsonSerializer.SerializeToElement(new
        {
            workspaceId = scoped ? (int?)fixture.WorkspaceId : null, query = "AI search fixture"
        }, IgnoreNulls)));

        Assert.True(first.Success, first.Content);
        Assert.StartsWith("Found 1000 tasks.", first.Content);
        var firstPage = Assert.IsType<PageDto<TaskSummaryDto>>(first.Data);
        Assert.Equal(5, firstPage.Items.Count);
        Assert.Equal(1000, firstPage.TotalCount);
        Assert.NotNull(firstPage.NextCursor);
        Assert.All(firstPage.Items, task =>
        {
            Assert.True(task.DescriptionPreview.Length < 4000);
            Assert.Null(task.Metadata);
            Assert.True(task.StepPreview.Count <= 3);
        });

        var specific = await executor.ExecuteAsync(new AiToolCall("search_tasks", JsonSerializer.SerializeToElement(new
        {
            workspaceId = scoped ? (int?)fixture.WorkspaceId : null, query = "AI search fixture 0999"
        }, IgnoreNulls)));
        Assert.True(specific.Success, specific.Content);
        var specificPage = Assert.IsType<PageDto<TaskSummaryDto>>(specific.Data);
        Assert.Equal("AI search fixture 0999", Assert.Single(specificPage.Items).Title);
        Assert.Equal(1, specificPage.TotalCount);
        Assert.StartsWith("Found 1 task.", specific.Content);
        Assert.Contains($"/boards?workspaceId={fixture.WorkspaceId}&taskId=", specific.Content);
    }

    [Fact]
    public async Task ListBoards_ReturnsBoundedResultsAndCanFindOffPageBoard()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.SeedAiReadCollectionsAsync(0, 200);
        var executor = fixture.CreateAiExecutor();
        var first = await executor.ExecuteAsync(new AiToolCall("list_boards",
            JsonSerializer.SerializeToElement(new { workspaceId = fixture.WorkspaceId })));
        Assert.True(first.Success, first.Content);
        Assert.StartsWith("Found 201 boards.", first.Content);
        var page = Assert.IsType<PageDto<BoardSummaryDto>>(first.Data);
        Assert.Equal(10, page.Items.Count);
        Assert.Equal(201, page.TotalCount);
        Assert.NotNull(page.NextCursor);

        var specific = await executor.ExecuteAsync(new AiToolCall("list_boards", JsonSerializer.SerializeToElement(new
        {
            workspaceId = fixture.WorkspaceId, query = "AI board fixture 0199"
        })));
        Assert.True(specific.Success, specific.Content);
        var specificPage = Assert.IsType<PageDto<BoardSummaryDto>>(specific.Data);
        Assert.Equal("AI board fixture 0199", Assert.Single(specificPage.Items).Name);
        Assert.Equal(1, specificPage.TotalCount);
        Assert.StartsWith("Found 1 board.", specific.Content);
    }

    private static readonly JsonSerializerOptions IgnoreNulls = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    public async Task SearchTasks_UsesBoundedChecklistPreviewInsteadOfFullChildren()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var task = await fixture.GetTaskByTitleAsync("A1");
        await fixture.SeedStepsAsync(task.Id, 1000);
        var result = await fixture.CreateAiExecutor().ExecuteAsync(new AiToolCall("search_tasks",
            JsonSerializer.SerializeToElement(new { workspaceId = fixture.WorkspaceId, query = "A1" })));
        Assert.True(result.Success, result.Content);
        var summary = Assert.Single(Assert.IsType<PageDto<TaskSummaryDto>>(result.Data).Items);
        Assert.Equal(1000, summary.StepCount);
        Assert.Equal(3, summary.StepPreview.Count);
        Assert.Null(summary.Metadata);
        Assert.DoesNotContain("Checklist entry", result.Content);
    }

    [Fact]
    public async Task ReadTools_PreserveArchivedBoardLookupAndExcludeOtherWorkspace()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.AddTasksUnderArchivedParentsAsync();
        var executor = fixture.CreateAiExecutor();
        var boardResult = await executor.ExecuteAsync(new AiToolCall("list_boards",
            JsonSerializer.SerializeToElement(new { workspaceId = fixture.WorkspaceId, query = "Archived board" })));
        Assert.True(boardResult.Success, boardResult.Content);
        Assert.Equal("Archived board", Assert.Single(Assert.IsType<PageDto<BoardSummaryDto>>(boardResult.Data).Items).Name);
        var taskResult = await executor.ExecuteAsync(new AiToolCall("search_tasks",
            JsonSerializer.SerializeToElement(new { workspaceId = fixture.WorkspaceId, query = "Task under archived board" })));
        Assert.True(taskResult.Success, taskResult.Content);
        Assert.Equal("Task under archived board", Assert.Single(Assert.IsType<PageDto<TaskSummaryDto>>(taskResult.Data).Items).Title);
        var hidden = await executor.ExecuteAsync(new AiToolCall("search_tasks",
            JsonSerializer.SerializeToElement(new { workspaceId = fixture.WorkspaceId, query = "Task under archived workspace" })));
        Assert.True(hidden.Success, hidden.Content);
        Assert.Empty(Assert.IsType<PageDto<TaskSummaryDto>>(hidden.Data).Items);
        Assert.DoesNotContain("Hidden board", boardResult.Content);
    }
}
