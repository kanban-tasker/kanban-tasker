using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(125)]
    [InlineData(0)]
    public async Task AnchoredStartCommandCannotResetCurrentQueryCooldownAndResumesOnlyAfterDeadline(int seconds)
    {
        var catalogReads = 0;
        var taskReads = 0;
        var model = PagedBoardModel(columnRead: _ =>
        {
            catalogReads++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 10)], "more-columns", "v1", 2,
                IsAnchoredWindow: catalogReads == 1));
        }, taskRead: _ =>
        {
            taskReads++;
            return Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]).Cursor is null
                ? Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], "more-tasks", "v1", 10))
                : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(seconds)));
        });
        await model.InitializeAsync();
        Assert.True(model.IsBoardAnchoredWindow);
        var column = Assert.Single(model.BoardColumns);
        column.ViewportTaskId = 77;
        column.ViewportTaskOffset = 18;
        var draft = model.CurrentTask;
        draft.Title = "Retained draft";
        await model.BoardTaskPages.Columns[0].Tasks.LoadMoreAsync();
        var deadline = model.BoardTaskPages.RetryNotBefore;
        var ownership = model.BoardTaskPages.OwnershipVersion;
        Assert.NotNull(deadline);
        var refreshEvents = 0;
        var startEvents = 0;
        model.RefreshBoardTaskPagesCommand.CanExecuteChanged += (_, _) => refreshEvents++;
        model.ShowFirstBoardColumnsCommand.CanExecuteChanged += (_, _) => startEvents++;
        model.NotifyBoardCooldownTimeChanged();
        Assert.Equal(1, refreshEvents);
        Assert.Equal(1, startEvents);
        Assert.Equal(1, catalogReads);
        Assert.Equal(2, taskReads);
        Assert.Equal(seconds == 0, model.ShowFirstBoardColumnsCommand.CanExecute(null));
        Assert.Equal(seconds == 0, model.RefreshBoardTaskPagesCommand.CanExecute(null));
        await model.ShowFirstBoardColumnsCommand.ExecuteAsync(null);
        if (seconds > 0)
        {
            // Also cover same-query non-command callers (reload/query/automatic recovery).
            var core = typeof(KanbanTasker.Presentation.ViewModels.BoardViewModel).GetMethod("RefreshBoardTaskQueryCoreAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            await (Task)core.Invoke(model, [true, false])!;
            Assert.Equal(1, catalogReads);
            Assert.Equal(2, taskReads);
            Assert.Equal(ownership, model.BoardTaskPages.OwnershipVersion);
            Assert.Equal(deadline, model.BoardTaskPages.RetryNotBefore);
            Assert.True(model.IsBoardAnchoredWindow);
            Assert.Equal(77, column.ViewportTaskId);
            Assert.Equal(18, column.ViewportTaskOffset);
            Assert.Equal("77", Assert.Single(column.Cards).Id);
        }
        else
        {
            Assert.Equal(2, catalogReads);
            Assert.Equal(3, taskReads);
            Assert.Equal(deadline, model.BoardTaskPages.RetryNotBefore); // Viewport origin reset is not deadline reset authority.
            Assert.False(model.IsBoardAnchoredWindow);
            Assert.Null(column.ViewportTaskId);
            Assert.Equal(0, column.ViewportTaskOffset);
        }
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Retained draft", draft.Title);
        model.CancelPagedReads();
    }

    [Theory]
    [InlineData(125)]
    [InlineData(0)]
    public void SharedThrottleOwnsOnlyMatchingErrorsAndTimeNotificationNeverReads(int seconds) => RunBoardUiTest(async () =>
    {
        var names = new[] { "Open", "Done", "Review" };
        var held = names.ToDictionary(name => name.ToUpperInvariant(), _ =>
            new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously));
        var calls = 0;
        var model = PagedBoardModel(columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            names.Select((name, index) => MoveColumn(index + 1, name, 10)).ToArray(), null, "v1", 3)), taskRead: _ =>
        {
            calls++;
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            return page.Cursor is not null ? held[query.ColumnGroup!].Task
                : Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary(names.Single(name => name.ToUpperInvariant() == query.ColumnGroup))
                    with { Id = Array.FindIndex(names, name => name.ToUpperInvariant() == query.ColumnGroup) + 77 }], "more", "v1", 10));
        });
        await model.InitializeAsync();
        var rows = model.BoardColumns.SelectMany(column => column.Cards).ToArray();
        var reads = model.BoardTaskPages.Columns.Select(column => column.Tasks.LoadMoreAsync()).ToArray();
        Assert.Equal(6, calls); // All three continuations were dispatched before either rejection.
        foreach (var name in new[] { "OPEN", "DONE" })
            held[name].SetException(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(seconds)));
        held["REVIEW"].SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable", "unavailable"));
        await Task.WhenAll(reads);
        Assert.True(model.HasBoardCooldownNotice);
        Assert.Equal(seconds == 0, model.CanRetryBoardRead);
        Assert.Contains("Loaded cards are kept", model.BoardFeedbackMessage);
        Assert.DoesNotContain("Could not load more results", model.BoardFeedbackMessage);
        Assert.All(model.BoardColumns.Where(column => column.Name != "Review"), column =>
        {
            Assert.True(column.HasPagingError); // The real failed continuation still blocks automatic demand.
            Assert.False(column.HasVisiblePagingError);
            Assert.False(column.HasPagingStatus);
        });
        var other = model.BoardColumns.Single(column => column.Name == "Review");
        Assert.True(other.HasVisiblePagingError);
        Assert.True(other.HasPagingStatus);
        Assert.Contains("Could not load more results", other.PagingError);
        Assert.Equal(rows, model.BoardColumns.SelectMany(column => column.Cards).ToArray());
        model.NotifyBoardCooldownTimeChanged();
        if (seconds > 0) await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(6, calls);
        Assert.True(other.HasVisiblePagingError);
        model.CancelPagedReads();
    });

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(402)]
    public void CurrentDenialSupersedesSharedCooldownAndClearsProtectedCards(int status) => RunBoardUiTest(async () =>
    {
        var held = new[] { new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var calls = 0;
        var model = PagedBoardModel(columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", 10), MoveColumn(2, "Done", 10)], null, "v1", 2)), taskRead: _ =>
        {
            calls++;
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            return Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]).Cursor is not null
                ? held[query.ColumnGroup == "OPEN" ? 0 : 1].Task
                : Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary(query.ColumnGroup == "OPEN" ? "Open" : "Done")
                    with { Id = query.ColumnGroup == "OPEN" ? 77 : 88 }], "more", "v1", 10));
        });
        await model.InitializeAsync();
        var reads = model.BoardTaskPages.Columns.Select(column => column.Tasks.LoadMoreAsync()).ToArray();
        held[0].SetException(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(125)));
        held[1].SetException(new KanbanApiException((HttpStatusCode)status, "Denied", "denied"));
        await Task.WhenAll(reads);
        Assert.True(model.BoardTaskPages.IsAccessDenied);
        Assert.False(model.HasBoardCooldownNotice);
        Assert.Null(model.BoardTaskPages.RetryNotBefore);
        Assert.Empty(model.BoardColumns);
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.TaskDetails);
        Assert.NotEmpty(model.BoardVisibleLoadError);
        model.NotifyBoardCooldownTimeChanged();
        Assert.Equal(4, calls);
        model.CancelPagedReads();
    });

    [Fact]
    public async Task ReplacementOwnerCannotInheritPriorThrottleNoticeOrRetryDisablement()
    {
        var oldCalls = 0;
        var model = PagedBoardModel(taskRead: _ =>
        {
            oldCalls++;
            return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(125)));
        });
        await model.InitializeAsync();
        Assert.True(model.HasBoardCooldownNotice);
        Assert.False(model.CanRetryBoardRead);
        var newCalls = 0;
        var replacement = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(true),
            nameof(IClientBoardTaskSession.ReadEditorConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
            nameof(IClientBoardTaskPageReader.ReadBoardColumnsPageAsync) => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1)], null, "replacement", 1)),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => NewRows(),
            _ => throw new InvalidOperationException(method.Name)
        });
        Task<PageDto<TaskSummaryDto>> NewRows()
        {
            newCalls++;
            return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Id = 999 }], null, "replacement", 1));
        }
        model.CancelPagedReads();
        model.ConfigureCloudPaging(replacement, 11, new(8, 2), () => true, action => action());
        await model.InitializeAsync();
        model.NotifyBoardCooldownTimeChanged(); // A late presentation wakeup is not HTTP authority.
        Assert.False(model.HasBoardCooldownNotice);
        Assert.True(model.CanRetryBoardRead);
        Assert.Empty(model.BoardCooldownMessage);
        Assert.Equal(1, oldCalls);
        Assert.Equal(1, newCalls);
        Assert.Equal("999", Assert.Single(model.BoardColumns[0].Cards).Id);
    }
}
