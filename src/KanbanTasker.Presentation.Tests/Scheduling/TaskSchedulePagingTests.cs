using System.Reflection;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskSchedulePagingTests
{
    [Fact]
    public async Task CompletedEmptyTodayShowsEmptyStateInsteadOfBlankPagedList()
    {
        var state = new State();
        state.Owner.First = Task.FromResult(new PageDto<AgendaTaskDto>([], null, "v1", 0));
        state.Summary = Task.FromResult(new TodaySummaryDto([], [], [], 0, 0, "v1"));
        var model = Create(state);

        await model.RefreshAsync();

        Assert.True(model.TodayPages.IsComplete);
        Assert.Equal(0, model.TodayPages.TotalCount);
        Assert.True(model.ShowTodayEmptyState);
        Assert.False(model.ShowTodayTaskList);
        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        model.TodayPages.Clear();
        Assert.False(model.ShowTodayEmptyState);
        Assert.Contains(nameof(model.ShowTodayEmptyState), notifications);
        Assert.Contains(nameof(model.ShowTodayTaskList), notifications);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadingAndFailedTodayAreNotReportedAsEmpty(bool home)
    {
        var state = new State();
        var response = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        state.Owner.First = response.Task;
        var model = Create(state);
        if (home) model.ConfigureForTodayView();
        var availability = new List<bool>();
        model.RefreshAgendaCommand.CanExecuteChanged += (_, _) =>
            availability.Add(model.RefreshAgendaCommand.CanExecute(null));
        var loading = model.RefreshAsync();

        Assert.True(model.IsLoading);
        Assert.False(Assert.Single(availability));
        Assert.False(model.ShowTodayEmptyState);
        response.SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"));
        await loading;

        Assert.True(availability.Last());
        Assert.True(model.HasLoadError);
        if (home) Assert.Equal("today-due", Assert.Single(state.Requests).Section);
        Assert.False(model.ShowTodayEmptyState);
        Assert.True(model.ShowTodayTaskList);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task EmptyTodayRefreshFailureKeepsErrorVisibleInsteadOfEmptyState()
    {
        var state = new State();
        state.Owner.First = Task.FromResult(new PageDto<AgendaTaskDto>([], null, "v1", 0));
        state.Summary = Task.FromResult(new TodaySummaryDto([], [], [], 0, 0, "v1"));
        var model = Create(state);
        await model.RefreshAsync();
        state.Owner.First = Task.FromException<PageDto<AgendaTaskDto>>(
            new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"));

        await model.RefreshAsync();

        Assert.True(model.HasLoadError);
        Assert.False(model.ShowTodayEmptyState);
        Assert.True(model.ShowTodayTaskList);
        model.CancelAgendaReads();
    }

    [Fact]
    public void LocalTodayRetainsExistingEmptyAndPopulatedStates()
    {
        var state = new State();
        state.Owner.Cloud = false;
        var model = Create(state);

        Assert.True(model.ShowTodayEmptyState);
        Assert.False(model.ShowTodayTaskList);
        model.TodayTasks.Add(new(new TaskDto { Id = 88 }, "Local board"));
        Assert.False(model.ShowTodayEmptyState);
        Assert.True(model.ShowTodayTaskList);
        model.CancelAgendaReads();
    }

    [Fact]
    public void CloudSessionEventsDoNotClearLocalTodayState()
    {
        var state = new State();
        state.Owner.Cloud = false;
        var model = Create(state);
        model.TodayTasks.Add(new(new TaskDto { Id = 88 }, "Local board"));
        state.Owner.ChangeAccount();
        state.Owner.ChangeWorkspace();
        Assert.Equal(88, Assert.Single(model.TodayTasks).Task.Id);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task TodayRefreshReplacesDueListItemSnapshotEvenWhenIdIsUnchanged()
    {
        var due = DateTimeOffset.Now;
        var state = new State
        {
            Summary = Task.FromResult(new TodaySummaryDto([], [],
                [new() { Id = 12, Title = "Review", List = new() { Name = "Design" }, DueAt = due }], 2, 0, "v1"))
        };
        var model = Create(state);
        model.ConfigureForTodayView();
        await model.RefreshAsync();
        var before = Assert.Single(model.ListItemsDueToday);

        state.Summary = Task.FromResult(new TodaySummaryDto([], [],
            [new() { Id = 12, Title = "Publish", List = new() { Name = "Release" }, DueAt = due.AddMinutes(5) }], 2, 0, "v1"));
        await model.RefreshAgendaCommand.ExecuteAsync(null);

        var after = Assert.Single(model.ListItemsDueToday);
        Assert.NotSame(before, after);
        Assert.Equal("Publish", after.Title);
        Assert.Equal("Release", after.List?.Name);
        Assert.Equal(due.AddMinutes(5), after.DueAt);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HomeLoadsTodayAndSummaryWithoutReadingTheCalendarOnOpenOrRefresh()
    {
        var state = new State
        {
            Summary = Task.FromResult(new TodaySummaryDto([], [], [new() { Id = 12 }], 200, 0, "v1")),
            CachedTodo = [new() { Id = 42, Importance = "high" }, new() { Id = 43, Importance = "high", Status = "completed" }]
        };
        var model = Create(state);
        model.ConfigureForTodayView();

        await model.RefreshAsync();

        var read = Assert.Single(state.Requests);
        Assert.Equal("today-due", read.Section);
        Assert.Equal(AgendaScope.Current, read.Query.Scope);
        Assert.Equal(3, read.Query.WorkspaceId);
        Assert.Equal("2 of 200 tasks", model.TodayTaskCountText);
        Assert.Equal(12, Assert.Single(model.ListItemsDueToday).Id);
        Assert.Equal(42, Assert.Single(model.MicrosoftTodoImportantTasks).Id);
        Assert.False(model.IsLoading);
        Assert.False(model.HasLoadError);
        await model.RefreshQuickBoardsAsync("far board");
        Assert.Equal("far board", Assert.Single(state.BoardQueries).Query);
        await model.RefreshAgendaCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "today-due", "today-due" }, state.Requests.Select(request => request.Section));
        Assert.Empty(model.SelectedDateTasks);
        Assert.Null(model.DatePages.TotalCount);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task CalendarShowsOnlyPanelProgressUntilRowsArriveThenOnlyFooterProgress()
    {
        var state = new State();
        var firstDay = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Owner.Read = (query, page) => query.TimeZoneId is null ? ThousandRows(query, page) : firstDay.Task;
        var model = Create(state);
        var initial = model.RefreshAsync();

        Assert.True(model.IsLoading);
        Assert.True(model.DatePages.IsLoading);
        Assert.True(model.ShowSelectedDateLoading);
        Assert.False(model.ShowSelectedDateTaskList);

        firstDay.SetResult(new([ScheduleRow(1)], "next", "v1", 2));
        await initial;
        Assert.False(model.ShowSelectedDateLoading);
        Assert.True(model.ShowSelectedDateTaskList);

        var next = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Owner.Read = (_, _) => next.Task;
        var more = model.LoadMoreDateCommand.ExecuteAsync(null);
        Assert.True(model.DatePages.IsLoading);
        Assert.False(model.ShowSelectedDateLoading);
        Assert.True(model.ShowSelectedDateTaskList);
        Assert.Single(model.SelectedDateTasks);
        next.SetResult(new([ScheduleRow(2)], null, "v1"));
        await more;
        Assert.Equal(2, model.SelectedDateTasks.Count);
        Assert.False(model.DatePages.IsLoading);

        var switched = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.DateWindowChanged += (_, _) => published.TrySetResult();
        state.Owner.Read = (_, _) => switched.Task;
        model.SelectedDate = model.SelectedDate.AddDays(1);
        Assert.False(model.IsLoading);
        Assert.True(model.ShowSelectedDateLoading);
        Assert.False(model.ShowSelectedDateTaskList);
        switched.SetResult(new([], null, "v2", 0));
        await published.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(model.ShowSelectedDateLoading);
        Assert.Equal("0 tasks", model.SelectedDateTaskCountText);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task TodayAndSelectedDayAreIndependentBoundedPagesWithFullCounts()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal(new[] { "today-due", "calendar" }, state.Requests.Select(request => request.Section));
        Assert.All(state.Requests, request => Assert.Null(request.Page.Cursor));
        Assert.Equal("2 of 200 tasks", model.TodayTaskCountText);
        Assert.Equal("2 of 200 tasks", model.SelectedDateTaskCountText);
        var date = state.Requests[1].Query;
        Assert.Equal(TimeZoneInfo.Local.Id, date.TimeZoneId);
        Assert.Null(state.Requests[0].Query.TimeZoneId);
        Assert.InRange((date.To!.Value - date.From!.Value).TotalHours, 23, 25);
        Assert.Empty(model.AllTasks);
        Assert.Empty(model.Boards);
        var retained = model.TodayTasks[0];
        await model.LoadMoreTodayCommand.ExecuteAsync(null);
        Assert.Same(retained, model.TodayTasks[0]);
        Assert.Equal("3 of 200 tasks", model.TodayTaskCountText);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DelayedSummaryCannotPublishAfterAccountOrWorkspaceChanges(bool account)
    {
        var state = new State();
        var delayed = new TaskCompletionSource<TodaySummaryDto>();
        state.Summary = delayed.Task;
        var model = Create(state);
        var loading = model.RefreshAsync();
        if (account) state.Owner.ChangeAccount(); else state.Owner.ChangeWorkspace();
        delayed.SetResult(new([], [], [new() { Id = 12 }], 1, 0, "v1"));
        await loading;
        Assert.Empty(model.TodayTasks);
        Assert.Empty(model.ListItemsDueToday);
        Assert.Empty(model.SelectedDateTasks);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task QuickBoardSearchIsServerSideAndOwnerBound()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync("far board");
        Assert.Equal("far board", Assert.Single(state.BoardQueries).Query);
        Assert.Equal(3, state.BoardQueries[0].WorkspaceId);
        Assert.Equal(500, model.QuickBoardPages.TotalCount);
        Assert.Single(model.QuickBoards);
        state.Owner.ChangeWorkspace();
        Assert.Empty(model.QuickBoards);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task ClosingViewRejectsLateTodayRowsAndSkipsDependentRequests()
    {
        var state = new State();
        var delayed = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        state.Owner.First = delayed.Task;
        var model = Create(state);
        var loading = model.RefreshAsync();
        model.CancelAgendaReads();
        delayed.SetResult(new([new() { Id = 9 }], null, "v1", 1));
        await loading;
        Assert.Empty(model.TodayTasks);
        Assert.Single(state.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task QuickBoardDeniedContinuationClearsRenderedChoices(HttpStatusCode status)
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        state.BoardRead = _ => Task.FromException<PageDto<AgendaBoardSummaryDto>>(new KanbanApiException(status, "Denied"));
        await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        Assert.True(model.QuickBoardPages.IsAccessDenied);
        Assert.Empty(model.QuickBoards);
        Assert.Null(model.QuickBoardPages.TotalCount);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task QuickBoardRevisionRefreshReplacesRemovedRowsAndPreservesServerOrder()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        state.BoardRead = page => page.Cursor is not null
            ? Task.FromException<PageDto<AgendaBoardSummaryDto>>(new KanbanApiException(HttpStatusCode.Conflict,
                "Changed", "paging_collection_changed"))
            : Task.FromResult(new PageDto<AgendaBoardSummaryDto>([Board(42), Board(17)], null, "v2", 2));
        await model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        Assert.Equal([42, 17], model.QuickBoards.Select(board => board.Id));
        Assert.Equal(2, model.QuickBoardPages.TotalCount);
        Assert.Equal(3, state.BoardQueries.Count);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task QuickBoardLateResponseCannotRestoreChoicesAfterWorkspaceChange()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        await model.RefreshQuickBoardsAsync();
        var delayed = new TaskCompletionSource<PageDto<AgendaBoardSummaryDto>>();
        state.BoardRead = _ => delayed.Task;
        var request = model.LoadMoreQuickBoardsCommand.ExecuteAsync(null);
        state.Owner.ChangeWorkspace();
        delayed.SetResult(new([Board(77)], null, "v1"));
        await request;
        Assert.Empty(model.QuickBoards);
        model.CancelAgendaReads();
    }

    private static AgendaBoardSummaryDto Board(int id) => new(id, 3, "Workspace", $"Board {id}", "",
        DateTimeOffset.UnixEpoch, null, 0);

    private static TaskScheduleViewModel Create(State state, KanbanApiClient? api = null, IApiAccessTokenProvider? tokens = null)
    {
        var workspace = Proxy<IWorkspaceSelectionService>(state);
        var backend = Proxy<IBackendSessionService>(state);
        var tasks = Proxy<ITaskServices>(state);
        var boards = Proxy<IBoardServices>(state);
        var editor = new AgendaTaskEditorViewModel(tasks, boards, Proxy<ITagServices>(state), workspace,
            Proxy<IBackendAvailabilityService>(state), new KanbanApiClient(new HttpClient()), Proxy<INavigationService>(state), backend);
        return new(boards, tasks, null!, Proxy<MyPlatePagingTests.IPagedAgenda>(state),
            Proxy<IMicrosoftTodoSyncService>(state), Proxy<ISettingsService>(state), editor, backend, workspace, api, tokens);
    }

    private static T Proxy<T>(State state) where T : class
    {
        var result = DispatchProxy.Create<T, ScheduleProxy>();
        ((ScheduleProxy)(object)result).Schedule = state;
        ((ScheduleProxy)(object)result).State = state.Owner;
        return result;
    }

    public sealed class State
    {
        public MyPlatePagingTests.Fixture Owner { get; } = new();
        public IReadOnlyList<MicrosoftTodoTaskCacheDto> CachedTodo { get; set; } = [];
        public List<(string Section, AgendaQuery Query, PageRequest Page)> Requests { get; } = [];
        public List<AgendaQuery> BoardQueries { get; } = [];
        public List<(AgendaBoardsQuery Query, PageRequest Page)> BoardChoiceQueries { get; } = [];
        public Func<AgendaBoardsQuery, PageRequest, Task<PageDto<AgendaBoardSummaryDto>>>? BoardChoiceRead { get; set; }
        public Task<TodaySummaryDto> Summary { get; set; } = Task.FromResult(new TodaySummaryDto([], [], [], 200, 100, "v1"));
        public Func<PageRequest, Task<PageDto<AgendaBoardSummaryDto>>> BoardRead { get; set; } = _ =>
            Task.FromResult(new PageDto<AgendaBoardSummaryDto>([Board(8)], "more", "v1", 500));
    }

    public class ScheduleProxy : MyPlatePagingTests.FixtureProxy
    {
        public State Schedule { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "Get" && args![0] is "MicrosoftTodoShowOnHome") return Schedule.CachedTodo.Count > 0;
            if (method?.Name == "GetCachedTasks") return Schedule.CachedTodo;
            if (method?.Name == "ReadTodaySummaryAsync") return Schedule.Summary;
            if (method?.Name == "ReadTasksPageAsync")
                Schedule.Requests.Add(((string)args![0]!, (AgendaQuery)args[1]!, (PageRequest)args[2]!));
            if (method?.Name == "ReadBoardsPageAsync")
            {
                Schedule.BoardQueries.Add((AgendaQuery)args![0]!);
                return Schedule.BoardRead((PageRequest)args![1]!);
            }
            if (method?.Name == "ReadBoardChoicesPageAsync")
            {
                var query = (AgendaBoardsQuery)args![0]!;
                var page = (PageRequest)args[1]!;
                Schedule.BoardChoiceQueries.Add((query, page));
                Schedule.BoardQueries.Add(new() { Scope = query.Scope, WorkspaceId = query.WorkspaceId, Query = query.Query });
                if (Schedule.BoardChoiceRead is { } read) return read(query, page);
                if (query.AnchorBoardId is int id)
                    return Task.FromResult(new PageDto<AgendaBoardSummaryDto>([Board(id)], null, "v1", 500));
                return Schedule.BoardRead(page);
            }
            return base.Invoke(method, args);
        }
    }
}
