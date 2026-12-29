using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task ArchiveToggleChangesImmediatelyAndKeepsFeedbackForLatestRead()
    {
        var pending = new List<TaskCompletionSource<PageDto<TaskSummaryDto>>>();
        var reads = new List<string?>();
        var hold = false;
        var model = PagedBoardModel(taskRead: _ =>
        {
            reads.Add(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).Archive);
            if (!hold)
            {
                return Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0));
            }

            var result = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(result);
            return result.Task;
        });
        await model.InitializeAsync();
        hold = true;

        model.ShowArchive = true;
        Assert.True(model.ShowArchive);
        Assert.True(model.IsArchiveLoading);
        Assert.Equal("archived", reads.Last());

        model.ShowArchive = false;
        Assert.False(model.ShowArchive);
        Assert.True(model.IsArchiveLoading);
        Assert.Equal("active", reads.Last());
        Assert.Equal(2, pending.Count);

        pending[0].SetResult(new([], null, "v1", 0));
        await Task.Yield();
        Assert.True(model.IsArchiveLoading);

        pending[1].SetResult(new([], null, "v1", 0));
        for (var attempt = 0; attempt < 100 && model.IsArchiveLoading; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.False(model.IsArchiveLoading);
        Assert.False(model.HasLoadError);
        Assert.False(model.ShowArchive);
        model.ShowArchive = true;
        Assert.True(model.IsArchiveLoading);
        model.CancelPendingCardQuery();
        Assert.False(model.IsArchiveLoading);
        pending[2].SetResult(new([], null, "v1", 0));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CanceledPagedInitializationRetriesOnReturnWithoutDiscardingDraft(
        bool holdTaskPage, bool cancelPageReads)
    {
        var columns = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new TaskCompletionSource<PageDto<TaskSummaryDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var columnPage = new PageDto<BoardColumnSummaryDto>(
            [new(1, 7, "Open", "OPEN", 0, 0, 260, "", false, false, false, 1)
                { DefaultCategory = "Open" }], null, "v1", 1);
        var taskPage = new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Id = 77 }], null, "v1", 1);
        var columnReads = 0;
        var taskReads = 0;
        var model = PagedBoardModel(
            columnRead: _ => ++columnReads == 1 && !holdTaskPage
                ? columns.Task
                : Task.FromResult(columnPage),
            taskRead: _ => ++taskReads == 1 && holdTaskPage
                ? tasks.Task
                : Task.FromResult(taskPage));
        model.CurrentTask.Title = "Unsaved board draft";
        model.NoteText = "Uncommitted editor note";
        var draft = model.CurrentTask;
        using var cancellation = new CancellationTokenSource();

        var loading = model.InitializeAsync(true, cancellation.Token);
        Assert.False(loading.IsCompleted);
        Assert.True(model.IsLoading);
        Assert.Equal(1, columnReads);
        Assert.Equal(holdTaskPage ? 1 : 0, taskReads);

        cancellation.Cancel();
        if (cancelPageReads)
        {
            model.CancelPendingCardQuery();
        }
        if (holdTaskPage)
        {
            tasks.SetResult(taskPage);
        }
        else
        {
            columns.SetResult(columnPage);
        }
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(model.IsLoading);
        Assert.False(model.IsProgressRingActive);
        Assert.False(model.HasLoadError);
        Assert.Same(draft, model.CurrentTask);

        await model.InitializeAsync(true, CancellationToken.None);

        Assert.Equal(2, columnReads);
        Assert.Equal(holdTaskPage || !cancelPageReads ? 2 : 1, taskReads);
        Assert.Equal("77", Assert.Single(Assert.Single(model.BoardColumns).Cards).Id);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsaved board draft", draft.Title);
        Assert.Equal("Uncommitted editor note", model.NoteText);
        Assert.False(model.IsLoading);
    }

    [Fact]
    public async Task ExplicitRetryRecoversFailedInitialReadWithoutDiscardingDraft()
    {
        var capabilityReads = 0;
        var reader = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => ++capabilityReads == 1
                ? Task.FromException<bool>(new InvalidOperationException("Read unavailable"))
                : Task.FromResult(false),
            nameof(IClientBoardTaskSession.ReadLegacyBoardConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
            nameof(IClientBoardTaskSession.ReadLegacyBoardTasksAsync) => Task.FromResult<IReadOnlyList<TaskDto>>([]),
            _ => throw new InvalidOperationException(method.Name)
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask.Title = "Unsaved draft";
        model.CurrentTask.Description = "Uncommitted notes";
        model.CurrentTask.Category = "Review";
        model.CurrentTask.ColorKey = "High";
        model.CurrentTask.Tags.Add("Draft tag");
        model.CurrentTask.Steps.Add(new() { Id = 0, Title = "Draft step" });
        model.CurrentTask.RecurrenceKind = "Weekly";
        model.CurrentTask.RecurrenceInterval = 3;
        model.CurrentTask.TimeDue = "invalid unsaved time";
        model.NoteText = "Uncommitted editor note";
        model.NewStepTitle = "Unsubmitted step";
        var draft = model.CurrentTask;
        var dateError = draft.DateValidationError;

        await model.InitializeAsync();
        Assert.True(model.HasLoadError);
        Assert.Equal(1, capabilityReads);

        await model.RetryLoadAsync();
        Assert.False(model.HasLoadError);
        Assert.Equal(2, capabilityReads);
        Assert.Equal("Unsaved draft", model.CurrentTask.Title);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Uncommitted notes", draft.Description);
        Assert.Equal("Review", draft.Category);
        Assert.Equal("High", draft.ColorKey);
        Assert.Equal("Draft tag", Assert.Single(draft.Tags));
        Assert.Equal("Draft step", Assert.Single(draft.Steps).Title);
        Assert.Equal("Weekly", draft.RecurrenceKind);
        Assert.Equal(3, draft.RecurrenceInterval);
        Assert.Equal("invalid unsaved time", draft.TimeDue);
        Assert.Equal(dateError, draft.DateValidationError);
        Assert.Equal("Uncommitted editor note", model.NoteText);
        Assert.Equal("Unsubmitted step", model.NewStepTitle);
    }

    [Fact]
    public async Task ExplicitRetryDoesNotDuplicateInFlightInitialRead()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            reads++;
            return method.Name switch
            {
                nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => pending.Task,
                nameof(IClientBoardTaskSession.ReadLegacyBoardConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
                nameof(IClientBoardTaskSession.ReadLegacyBoardTasksAsync) => Task.FromResult<IReadOnlyList<TaskDto>>([]),
                _ => throw new InvalidOperationException(method.Name)
            };
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        var loading = model.InitializeAsync();
        await model.RetryLoadAsync();
        Assert.Equal(1, reads);
        pending.SetResult(false);
        await loading;
        Assert.Equal(3, reads);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExplicitRetryDoesNotReplaceNewerEditorOrPublishForReplacementOwner(bool followup, bool replaceOwner)
    {
        var capabilityReads = 0;
        var holdTasks = false;
        var failTasks = false;
        var pending = new TaskCompletionSource<IReadOnlyList<TaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => !followup && ++capabilityReads == 1
                ? Task.FromException<bool>(new InvalidOperationException("Read unavailable"))
                : Task.FromResult(false),
            nameof(IClientBoardTaskSession.ReadLegacyBoardConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
            nameof(IClientBoardTaskSession.ReadLegacyBoardTasksAsync) => failTasks
                ? Task.FromException<IReadOnlyList<TaskDto>>(new InvalidOperationException("Follow-up read unavailable"))
                : holdTasks
                ? pending.Task
                : Task.FromResult<IReadOnlyList<TaskDto>>([new() { Id = 77, BoardId = 7, Title = "Original server row" }]),
            _ => throw new InvalidOperationException(method.Name)
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        await model.InitializeAsync();
        model.CurrentTask = new PresentationTask(new TaskDto { BoardId = 7, Title = "Earlier editor draft" });
        if (followup)
        {
            failTasks = true;
            await model.RetryLoadAsync();
            failTasks = false;
        }
        Assert.True(model.HasLoadError);
        holdTasks = true;
        var retry = model.RetryLoadAsync();

        if (replaceOwner)
        {
            model.ConfigureCloudPaging(reader, 11, new(8, 2), () => true, action => action());
        }
        var newerDraft = new PresentationTask(new TaskDto { BoardId = 7, Title = "Newer full editor draft", Description = "New notes" });
        model.CurrentTask = newerDraft;
        pending.SetResult([new() { Id = 99, BoardId = 7, Title = "Recovery server row" }]);
        await retry;

        Assert.Same(newerDraft, model.CurrentTask);
        Assert.Equal("Newer full editor draft", model.CurrentTask.Title);
        Assert.Equal("New notes", model.CurrentTask.Description);
        Assert.Equal(!replaceOwner, model.Board.Tasks.Any(task => task.ID == 99));
        if (!replaceOwner)
        {
            Assert.False(model.HasLoadError);
        }
    }
}
