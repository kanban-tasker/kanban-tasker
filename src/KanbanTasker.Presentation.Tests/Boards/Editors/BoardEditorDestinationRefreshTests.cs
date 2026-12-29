using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaskSaveCommandShowsPendingStateAndPreservesFailureRecovery(bool fails)
    {
        var completion = new TaskCompletionSource<TaskDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        TaskDto? submitted = null;
        var model = PagedBoardModel(effective: true,
            metadata: new TaskMetadataDto { Id = 77, BoardId = 7, Title = "Task", Category = "Open" },
            mutation: method =>
            {
                Assert.Equal(nameof(IClientBoardTaskSession.SaveOwnedTaskAsync), method.Name);
                calls++;
                submitted = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![1]);
                return completion.Task;
            });
        await model.InitializeAsync();
        await model.EditTaskAsync(77);
        model.CurrentTask.Title = "Preserve this edit";
        var draft = model.CurrentTask;
        var command = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(model.SaveTaskCommand);
        var pending = command.ExecuteAsync(null);
        Assert.True(command.IsRunning);
        Assert.False(command.CanExecute(null));
        Assert.True(model.IsPaneOpen);
        Assert.Equal("Preserve this edit", submitted!.Title);
        if (fails) completion.SetException(new InvalidOperationException("Synthetic save failure"));
        else completion.SetResult(submitted);
        await pending;
        Assert.False(command.IsRunning);
        Assert.True(command.CanExecute(null));
        Assert.Equal(1, calls);
        Assert.Equal(fails, model.IsPaneOpen);
        if (fails)
        {
            Assert.Same(draft, model.CurrentTask);
            Assert.Equal("Preserve this edit", model.CurrentTask.Title);
            Assert.Contains("Synthetic save failure", model.TaskSaveErrorMessage);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PagedRefreshUpdatesOpenEditorColorsWithoutReplacingDraftOrSelection(bool inline)
    {
        var color = "#123456";
        var model = PagedBoardModel(
            metadata: new TaskMetadataDto
            {
                Id = 77, BoardId = 7, Title = "Task", Category = "Open", Tags = "Exact",
                TagDisplay = inline ? [new(11, "Exact", 3, "Exact", color)] : null
            },
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(
                [MoveSummary("Open") with { Tags = "Exact", TagDisplay = inline ? [new(11, "Exact", 3, "Exact", color)] : null }],
                null, "v1", 1)),
            tagRead: _ => Task.FromResult<IReadOnlyList<TaskTagDto>>(
                [new() { Id = 3, WorkspaceId = 11, Name = "Exact", ColorHex = color },
                 new() { Id = 4, WorkspaceId = 11, Name = "Draft only", ColorHex = "#fedcba" }]));
        await model.InitializeAsync();
        await model.EditTaskAsync(77);
        var draft = model.CurrentTask;
        draft.Description = "Unsubmitted text";
        model.ApplyTags(["Exact", "Draft only"],
            [new TaskTagDto { Id = 3, Name = "Exact", ColorHex = color },
             new TaskTagDto { Id = 4, Name = "Draft only", ColorHex = "#fedcba" }]);

        color = "#abcdef";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);

        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsubmitted text", draft.Description);
        Assert.Equal(new[] { "Exact", "Draft only" }, draft.Tags);
        Assert.Equal("#abcdef", model.CurrentTaskTagChips[0].ColorHex);
        Assert.Equal("#fedcba", model.CurrentTaskTagChips[1].ColorHex);
        if (!inline) Assert.Null(draft.TagDisplay);
        Assert.Equal("#abcdef", Assert.Single(Assert.Single(model.BoardColumns).Cards).TagChips[0].ColorHex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorSaveRefreshesPreviouslyEmptyAdmittedDestinationInTheSameBoardWindow(bool readmitDuringCatalogRefresh)
    {
        var saved = false;
        var destinationReads = 0;
        var catalogStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalogResult = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(effective: true,
            metadata: new TaskMetadataDto { Id = 77, BoardId = 7, Title = "Task", Category = "Open" },
            columnRead: _ =>
            {
                if (saved && readmitDuringCatalogRefresh)
                {
                    catalogStarted.TrySetResult();
                    return catalogResult.Task;
                }
                return Task.FromResult(ReadHeaders());
            },
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                if (query.EffectiveColumnId == 2) destinationReads++;
                var containsTask = query.EffectiveColumnId == (saved ? 2 : 1);
                return Task.FromResult(new PageDto<TaskSummaryDto>(
                    containsTask ? [MoveSummary(saved ? "Review" : "Open")] : [],
                    null, saved ? "v2" : "v1", containsTask ? 1 : 0));
            },
            mutation: method =>
            {
                Assert.Equal(nameof(IClientBoardTaskSession.SaveOwnedTaskAsync), method.Name);
                var task = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![1]);
                Assert.Equal("Review", task.Category);
                saved = true;
                return Task.FromResult(task);
            });
        await model.InitializeAsync();
        var destination = model.BoardColumns.Single(column => column.Name == "Review");
        destination.SetTaskReadAdmission(!readmitDuringCatalogRefresh);
        Assert.Empty(destination.Cards);
        await model.EditTaskAsync(77);
        model.CurrentTask.Category = "Review";

        var saving = model.SaveTaskAsync();
        if (readmitDuringCatalogRefresh)
        {
            await catalogStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            destination.SetTaskReadAdmission(true);
            Assert.False(destination.LoadMoreCommand!.CanExecute(null));
            catalogResult.SetResult(ReadHeaders());
        }
        await saving.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(destination, model.BoardColumns.Single(column => column.Name == "Review"));
        Assert.Single(destination.Cards);
        Assert.True(destinationReads > 0);
        Assert.False(model.IsPaneOpen);

        PageDto<BoardColumnSummaryDto> ReadHeaders() => new(
            [AdmissionHeader(1, saved ? 0 : 1) with { Name = "Open" },
             AdmissionHeader(2, saved ? 1 : 0) with { Name = "Review" }],
            null, saved ? "v2" : "v1", 2);
    }
}
