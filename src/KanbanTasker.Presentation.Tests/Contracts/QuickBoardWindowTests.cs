using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskSchedulePagingTests
{
    [Fact]
    public async Task QuickBoardThousandRowWindowReachesBothEndsWithoutPinningOffPageSelection()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        for (var iteration = 0; model.QuickBoardPages.CanLoadMore && iteration < 40; iteration++)
        {
            model.CaptureQuickBoardAnchor(model.QuickBoards.Last().Id);
            await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
            Assert.InRange(model.QuickBoards.Count, 1, 300);
        }
        Assert.Equal(1000, model.QuickBoards.Last().Id);
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        Assert.DoesNotContain(model.QuickBoards, row => row.Id == 1);
        for (var iteration = 0; model.QuickBoardPages.CanLoadPrevious && iteration < 40; iteration++)
        {
            model.CaptureQuickBoardAnchor(model.QuickBoards.First().Id);
            await model.LoadPreviousQuickBoardsCommand.ExecuteAsync(null);
            Assert.InRange(model.QuickBoards.Count, 1, 300);
        }
        Assert.Equal(1, model.QuickBoards.First().Id);
        Assert.Equal(1000, model.QuickBoardPages.TotalCount);
        model.CaptureQuickBoardAnchor(model.QuickBoards.Last().Id);
        await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        Assert.Contains(state.BoardChoiceQueries, read => read.Query.BeforeBoardId is not null);
        Assert.Contains(state.BoardChoiceQueries, read => read.Query.AnchorBoardId is not null);
        Assert.All(state.BoardChoiceQueries, read => Assert.InRange(read.Page.PageSize, 1, 50));
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task CompleteSearchExclusionKeepsIndependentlyProvenRealSelectedBoard()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        await model.RefreshQuickBoardsAsync("narrow");
        Assert.Equal(999, Assert.Single(model.QuickBoards).Id);
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        Assert.Equal(1, model.QuickBoardPages.TotalCount);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task TailRevisionRefreshProvesEvictedSelectedScalarRatherThanTreatingSuffixAsComplete()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        for (var iteration = 0; model.QuickBoardPages.CanLoadMore && iteration < 40; iteration++)
        {
            model.CaptureQuickBoardAnchor(model.QuickBoards.Last().Id);
            await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        }
        Assert.DoesNotContain(model.QuickBoards, row => row.Id == 1);
        model.CaptureQuickBoardAnchor(1000);
        var read = state.BoardChoiceRead!;
        state.BoardChoiceRead = async (query, page) => (await read(query, page)) with { CollectionVersion = "v2" };
        await model.RefreshQuickBoardsAsync();
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        Assert.Equal("v2", model.QuickBoardPages.CollectionVersion);
        Assert.Equal(1000, model.QuickBoardPages.TotalCount);
        Assert.True(model.QuickBoardPages.HasEarlierResults);
        Assert.Equal(1, state.BoardChoiceQueries.Last().Query.AnchorBoardId);
        Assert.Equal("v2", state.BoardChoiceQueries.Last().Query.CollectionVersion);
        Assert.Equal(1, state.BoardChoiceQueries.Last().Page.PageSize);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task SelectedScalarChangedRevisionUsesUnfilteredPointNotSearchDefault()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var read = state.BoardChoiceRead!;
        state.BoardChoiceRead = async (query, page) => (await read(query, page)) with { CollectionVersion = "v2" };
        await model.RefreshQuickBoardsAsync("narrow");
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        var point = state.BoardChoiceQueries.Last().Query;
        Assert.Equal(string.Empty, point.Query);
        Assert.Equal(1, point.AnchorBoardId);
        Assert.Equal("v2", point.CollectionVersion);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldDeepRefreshCannotOverrideLatestVisibleInput()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        for (var index = 0; index < 5; index++)
        {
            model.CaptureQuickBoardAnchor(model.QuickBoards.Last().Id);
            await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        }
        model.CaptureQuickBoardAnchor(250);
        var original = state.BoardChoiceRead!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<PageDto<AgendaBoardSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.BoardChoiceRead = (query, page) =>
        {
            if (query.AnchorBoardId == 250)
            {
                entered.TrySetResult();
                return held.Task;
            }
            return original(query, page);
        };
        var refresh = model.RefreshQuickBoardsAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            model.CaptureQuickBoardAnchor(100);
            held.TrySetResult(new(Enumerable.Range(250, 50).Select(Board).ToArray(), null, "v1", 1000, IsAnchoredWindow: true));
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(100, model.VisibleQuickBoardId);
            Assert.Contains(model.QuickBoards, row => row.Id == 100);
        }
        finally
        {
            held.TrySetResult(new([], null, "v1", 0));
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            model.CancelAgendaReads();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HeldBoardPointCannotPublishAfterOwnerReplacementOrDialogClose(bool replacement)
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var held = new TaskCompletionSource<PageDto<AgendaBoardSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.BoardChoiceRead = (_, _) => held.Task;
        var choice = model.SelectQuickBoardAsync(Board(900));
        if (replacement) state.Owner.ChangeWorkspace();
        else model.CancelQuickBoardReads();
        held.SetResult(new([Board(900)], null, "v1", 1000));
        Assert.False(await choice.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(model.SelectedQuickBoard);
        Assert.Empty(model.QuickBoards);
        Assert.False(model.CanUseQuickBoard);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task MissingSelectedPointWithFailedAuthorityConfirmationRetiresRowsAndColumns(HttpStatusCode status)
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        state.BoardChoiceRead = (query, _) => Task.FromException<PageDto<AgendaBoardSummaryDto>>(
            query.AnchorBoardId is not null
                ? new KanbanApiException(HttpStatusCode.NotFound, "Missing", "paging_resource_not_found")
                : new KanbanApiException(status, "Authority confirmation failed"));
        Assert.False(await model.SelectQuickBoardAsync(Board(900)));
        Assert.Empty(model.QuickBoards);
        Assert.Null(model.SelectedQuickBoard);
        Assert.Null(model.QuickBoardPages.TotalCount);
        Assert.False(model.CanUseQuickBoard);
        Assert.Empty(model.QuickColumnPicker.Names);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task OrdinaryTransientPreservesRowsAndRawSelectionButDisablesWritesUntilRetry()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var original = state.BoardChoiceRead!;
        state.BoardChoiceRead = (_, _) => Task.FromException<PageDto<AgendaBoardSummaryDto>>(
            new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Temporary"));
        await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        Assert.Equal(50, model.QuickBoards.Count);
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.False(model.CanUseQuickBoard);
        state.BoardChoiceRead = original;
        await model.RefreshQuickBoardsAsync();
        Assert.True(model.CanUseQuickBoard);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task BoardCooldownRejectsAutomaticReadsAndAdmitsExplicitRetryAtDeadline()
    {
        var state = WindowState();
        var model = Create(state);
        var now = DateTimeOffset.UnixEpoch;
        typeof(KanbanTasker.Presentation.ViewModels.TaskScheduleViewModel)
            .GetProperty("QuickBoardClock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(model, (Func<DateTimeOffset>)(() => now));
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var original = state.BoardChoiceRead!;
        state.BoardChoiceRead = (_, _) => Task.FromException<PageDto<AgendaBoardSummaryDto>>(
            new KanbanApiException(HttpStatusCode.TooManyRequests, "Limited", retryAfter: TimeSpan.FromSeconds(10)));
        await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        var calls = state.BoardChoiceQueries.Count;
        Assert.False(model.LoadMoreQuickBoardsCommand.CanExecute(null));
        Assert.True(model.RefreshQuickBoardsCommand.CanExecute(null));
        await model.RefreshQuickBoardsCommand.ExecuteAsync(null);
        Assert.Equal(calls, state.BoardChoiceQueries.Count);
        now = now.AddSeconds(10);
        state.BoardChoiceRead = original;
        await model.RefreshQuickBoardsCommand.ExecuteAsync(null);
        Assert.True(model.CanUseQuickBoard);
        Assert.True(state.BoardChoiceQueries.Count > calls);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldOldSearchCannotReplaceNewSearchOrIndependentChoice()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var original = state.BoardChoiceRead!;
        var held = new TaskCompletionSource<PageDto<AgendaBoardSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.BoardChoiceRead = (query, page) => query.Query == "old" ? held.Task : original(query, page);
        var old = model.RefreshQuickBoardsAsync("old");
        await model.RefreshQuickBoardsAsync("narrow");
        held.SetResult(new([Board(777)], null, "v1", 1));
        await old.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(999, Assert.Single(model.QuickBoards).Id);
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task SameAccountAgendaRefreshRetainsRealOffPageBoardChoice()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        Assert.True(await model.SelectQuickBoardAsync(Board(900)));
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync("narrow");
        Assert.Equal(900, model.SelectedQuickBoard?.Id);
        Assert.True(model.CanUseQuickBoard);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task SelectedPointDeniedClearsProtectedRowsWithoutLosingRetryReachability(HttpStatusCode status)
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var original = state.BoardChoiceRead!;
        state.BoardChoiceRead = (_, _) => Task.FromException<PageDto<AgendaBoardSummaryDto>>(new KanbanApiException(status, "Denied"));
        Assert.False(await model.SelectQuickBoardAsync(Board(900)));
        Assert.Empty(model.QuickBoards);
        Assert.Null(model.SelectedQuickBoard);
        Assert.False(model.CanUseQuickBoard);
        state.BoardChoiceRead = original;
        await model.RefreshQuickBoardsAsync();
        Assert.True(model.CanUseQuickBoard);
        Assert.Equal(1000, model.QuickBoardPages.TotalCount);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task MalformedOffPageScalarCannotAuthorizeTaskCreation()
    {
        var state = WindowState();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        state.BoardChoiceRead = (_, _) => Task.FromResult(new PageDto<AgendaBoardSummaryDto>([Board(900), Board(901)], null, "v1", 1000));
        Assert.False(await model.SelectQuickBoardAsync(Board(900)));
        Assert.Equal(1, model.SelectedQuickBoard?.Id);
        Assert.False(model.CanUseQuickBoard);
        Assert.Contains("invalid page shape", model.QuickBoardError);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldCreateTokenCannotDispatchAfterRealBoardSelectionChanges()
    {
        var state = WindowState();
        var source = new RemoteBoardPagingTests.ColumnHttpFixture();
        using var transport = new QuickColumnHandler(source);
        var tokens = new RemoteBoardPagingTests.ColumnHeldTokens();
        var api = new KanbanApiClient(new HttpClient(new AuthHeaderHandler(tokens) { InnerHandler = transport })
            { BaseAddress = new("https://paging.test/") });
        var model = Create(state, api, tokens);
        await model.RefreshAsync();
        await model.RefreshQuickColumnsAsync(Board(2));
        tokens.Hold = true;
        var creation = model.AddTaskAsync(Board(2), model.QuickColumnPicker.SelectedName!,
            "Unsent raw title", "Unsent notes", "High", null, null, "None");
        Assert.NotNull(tokens.Pending);
        Assert.True(await model.SelectQuickBoardAsync(Board(3)));
        tokens.Pending!.SetResult("owner-token");
        Assert.False(await creation.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, source.Writes);
        Assert.Equal(3, model.SelectedQuickBoard?.Id);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task AcknowledgedCreateDoesNotAcquireANewPostWriteBoardGuardOrReplay()
    {
        var state = WindowState();
        var source = new RemoteBoardPagingTests.ColumnHttpFixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        HttpResponseMessage? receipt = null;
        using var transport = new QuickBoardWriteHandler(request =>
        {
            var response = source.Respond(request);
            if (request.Method == HttpMethod.Get) return Task.FromResult(response);
            receipt = response;
            entered.TrySetResult();
            return held.Task;
        });
        var tokens = new RemoteBoardPagingTests.ColumnHeldTokens();
        var api = new KanbanApiClient(new HttpClient(new AuthHeaderHandler(tokens) { InnerHandler = transport })
            { BaseAddress = new("https://paging.test/") });
        var model = Create(state, api, tokens);
        await model.RefreshAsync();
        await model.RefreshQuickColumnsAsync(Board(2));
        var creation = model.AddTaskAsync(Board(2), model.QuickColumnPicker.SelectedName!,
            "Acknowledged title", "Raw notes", "High", null, null, "None");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await model.SelectQuickBoardAsync(Board(3)));
            held.TrySetResult(receipt!);
            Assert.True(await creation.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, source.Writes);
        }
        finally
        {
            held.TrySetResult(receipt ?? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            await creation.WaitAsync(TimeSpan.FromSeconds(5));
            model.CancelAgendaReads();
        }
    }

    private sealed class QuickBoardWriteHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    private static State WindowState() => new()
    {
        BoardChoiceRead = (query, page) =>
        {
            if (query.Query == "narrow") return Task.FromResult(new PageDto<AgendaBoardSummaryDto>([Board(999)], null, "v1", 1));
            var offset = page.Cursor is not null ? int.Parse(page.Cursor)
                : query.BeforeBoardId is int before ? Math.Max(0, before - 1 - page.PageSize)
                : (query.AnchorBoardId ?? 1) - 1;
            var length = query.BeforeBoardId is int end ? Math.Min(page.PageSize, end - 1 - offset)
                : Math.Min(page.PageSize, 1000 - offset);
            var next = query.BeforeBoardId is not null ? offset > 0 ? Math.Max(0, offset - page.PageSize).ToString() : null
                : offset + length < 1000 ? (offset + length).ToString() : null;
            return Task.FromResult(new PageDto<AgendaBoardSummaryDto>(Enumerable.Range(offset + 1, length).Select(Board).ToArray(),
                next, "v1", page.Cursor is null ? 1000 : null, IsAnchoredWindow: query.AnchorBoardId is not null || query.BeforeBoardId is not null));
        }
    };
}
