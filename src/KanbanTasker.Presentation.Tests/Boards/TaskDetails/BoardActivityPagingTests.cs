using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task ActivityPagesAppendOlderUpdatesWithoutClearingDraft()
    {
        var requests = new List<PageRequest>();
        var reader = CreateProxy<IClientBoardPageReader>(method =>
        {
            Assert.Equal("ReadActivityPageAsync", method.Name);
            var request = (PageRequest)TestProxy.CurrentArguments![2]!;
            requests.Add(request);
            return Task.FromResult(request.Cursor is null
                ? new PageDto<TaskActivityEntryDto>([new() { Id = 3, TaskId = 77 }], "older", "v1", 2)
                : new PageDto<TaskActivityEntryDto>([new() { Id = 2, TaskId = 77 }], null, "v1"));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Keep my draft";
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        await model.LoadOlderActivityCommand.ExecuteAsync(null);
        Assert.Equal([3, 2], model.CurrentTaskActivityEntries.Select(item => item.Id));
        Assert.Equal("older", requests[1].Cursor);
        Assert.Equal("Keep my draft", model.ActivityDraftText);
    }

    [Fact]
    public async Task ClosedTaskPaneRejectsLateActivityResponse()
    {
        var pending = new TaskCompletionSource<PageDto<TaskActivityEntryDto>>();
        var reader = CreateProxy<IClientBoardPageReader>(_ => pending.Task);
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        var read = model.RefreshActivityPagesCommand.ExecuteAsync(null);
        model.IsPaneOpen = false;
        pending.SetResult(new([new() { Id = 3, TaskId = 77 }], null, "v1", 1));
        await read;
        Assert.Empty(model.CurrentTaskActivityEntries);
    }

    [Fact]
    public async Task ActivityCannotPublishThroughAReplacementOwnerWithTheSameTaskId()
    {
        var pending = new TaskCompletionSource<PageDto<TaskActivityEntryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = SummaryModel();
        model.ConfigureCloudPaging(CreateProxy<IClientBoardPageReader>(_ => pending.Task), 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        var read = model.RefreshActivityPagesCommand.ExecuteAsync(null);
        var replacementCommits = 0;
        model.ConfigureCloudPaging(CreateProxy<IClientBoardPageReader>(_ => throw new InvalidOperationException()), 22, new(8, 2),
            () => true, action => { replacementCommits++; action(); });
        pending.SetResult(new([new() { Id = 3, TaskId = 77 }], null, "v1", 1));
        await read;
        Assert.Empty(model.CurrentTaskActivityEntries);
        Assert.Empty(model.ActivityPages.Items);
        Assert.Equal(0, replacementCommits);
    }

    [Fact]
    public async Task ActivityPublicationRechecksAccountInsideCommit()
    {
        var reader = CreateProxy<IClientBoardPageReader>(_ => Task.FromResult(
            new PageDto<TaskActivityEntryDto>([new() { Id = 3, TaskId = 77 }], null, "v1", 1)));
        var model = SummaryModel();
        var current = true;
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, _ =>
        {
            current = false;
            throw new OperationCanceledException();
        });
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        Assert.Empty(model.CurrentTaskActivityEntries);
        Assert.Null(model.ActivityPages.TotalCount);
    }
}
