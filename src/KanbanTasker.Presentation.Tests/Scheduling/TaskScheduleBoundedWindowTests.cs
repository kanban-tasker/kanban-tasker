using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskSchedulePagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThousandRowsRemainReachableForwardReverseForwardInIndependentLegacyWindows(bool today)
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        var model = Create(state);
        await model.RefreshAsync();
        var pages = today ? model.TodayPages : model.DatePages;
        var rows = today ? model.TodayTasks : model.SelectedDateTasks;
        var other = today ? model.SelectedDateTasks : model.TodayTasks;
        var forward = today ? model.LoadMoreTodayCommand : model.LoadMoreDateCommand;
        var previous = today ? model.LoadPreviousTodayCommand : model.LoadPreviousDateCommand;
        void Capture(int id) { if (today) model.CaptureTodayTaskAnchor(id); else model.CaptureDateTaskAnchor(id); }
        for (var cycle = 0; cycle < 2; cycle++)
        {
            var reads = 0;
            while (pages.HasMore && reads++ < 60)
            {
                Capture(rows[Math.Max(0, rows.Count - 20)].Task.Id);
                await forward.ExecuteAsync(null);
                Assert.InRange(rows.Count, 1, 300);
                Assert.Equal(rows.Count, pages.Items.Count);
            }
            Assert.False(pages.HasMore);
            Assert.Equal(1000, rows.Last().Task.Id);
            Assert.Equal(1000, pages.TotalCount);
            Assert.Equal($"{rows.Count:N0} of {1000:N0} tasks", today ? model.TodayTaskCountText : model.SelectedDateTaskCountText);
            Assert.Equal(50, other.Count);
            Assert.Contains(rows, row => row.Task.FinishedAt is not null);
            if (cycle == 1) break;
            reads = 0;
            while (pages.HasEarlierResults && reads++ < 60)
            {
                Capture(rows[Math.Min(10, rows.Count - 1)].Task.Id);
                await previous.ExecuteAsync(null);
                Assert.InRange(rows.Count, 1, 300);
            }
            Assert.False(pages.HasEarlierResults);
            Assert.Equal(1, rows.First().Task.Id);
        }
        Assert.Equal(0, state.Owner.LegacyReads);
        Assert.All(state.Requests, request =>
        {
            Assert.Equal(50, request.Page.PageSize);
            Assert.Equal(AgendaTodayMode.Legacy, request.Query.TodayMode);
            Assert.False(request.Query.ExcludeCompleted);
            Assert.Equal(AgendaTaskOrder.Default, request.Query.Order);
        });
        Assert.Contains(state.Requests, request => request.Query.BeforeTaskId.HasValue);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldTodayForwardReadSamplesLatestViewportAndKeepsUnsentIndependentDraft()
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        var model = Create(state);
        await model.RefreshAsync();
        while (model.TodayTasks.Count < 300) await model.LoadMoreTodayCommand.ExecuteAsync(null);
        await model.OpenTaskAsync(model.TodayTasks[0]);
        var draft = model.TaskEditor.CurrentTask;
        draft.Title = "Unsent draft";
        model.CaptureTodayTaskAnchor(280);
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Owner.Read = (_, _) => held.Task;
        var loading = model.LoadMoreTodayCommand.ExecuteAsync(null);
        model.CaptureTodayTaskAnchor(70);
        held.SetResult(new(Enumerable.Range(301, 50).Select(ScheduleRow).ToArray(), "351", "v1", 1000));
        await loading.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(70, model.VisibleTodayTaskId);
        Assert.Contains(model.TodayTasks, row => row.Task.Id == 70);
        Assert.InRange(model.TodayTasks.Count, 1, 300);
        Assert.Same(draft, model.TaskEditor.CurrentTask);
        Assert.Equal("Unsent draft", draft.Title);
        Assert.Equal(50, model.SelectedDateTasks.Count);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldSameQueryRefreshKeepsNewUpwardIntentAndOriginalContinuation()
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        var model = Create(state);
        await model.RefreshAsync();
        while (model.TodayTasks.Count < 300) await model.LoadMoreTodayCommand.ExecuteAsync(null);
        model.CaptureTodayTaskAnchor(250);
        var old = model.TodayTasks.ToArray();
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        state.Owner.Read = (query, page) =>
        {
            if (first) { first = false; Assert.Equal(250, query.AnchorTaskId); return held.Task; }
            return ThousandRows(query, page, "v2");
        };
        var refresh = model.RefreshAgendaCommand.ExecuteAsync(null);
        Assert.True(model.RefreshAgendaCommand.IsRunning);
        Assert.False(model.RefreshAgendaCommand.CanExecute(null));
        Assert.Equal(old, model.TodayTasks);
        Assert.False(model.IsLoading);
        model.CaptureTodayTaskAnchor(10);
        held.SetResult(new(Enumerable.Range(250, 50).Select(ScheduleRow).ToArray(), "300", "v2", 1000, IsAnchoredWindow: true));
        await refresh.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(model.RefreshAgendaCommand.CanExecute(null));
        Assert.Equal(10, model.VisibleTodayTaskId);
        Assert.Equal(old, model.TodayTasks);
        Assert.Equal("v1", model.TodayPages.CollectionVersion);
        model.CaptureTodayTaskAnchor(280);
        state.Owner.Read = ThousandRows;
        await model.LoadMoreTodayCommand.ExecuteAsync(null);
        Assert.Null(state.Requests.Last().Query.AnchorTaskId);
        Assert.Equal("301", state.Requests.Last().Page.Cursor);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeniedSummaryRetiresAlreadyPublishedCloudRowsAndListPreview(HttpStatusCode status)
    {
        var state = new State();
        state.Summary = Task.FromException<TodaySummaryDto>(new KanbanApiException(status, "Denied"));
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Single(state.Requests); // No selected-date read is admitted after denial.
        Assert.Empty(model.TodayTasks);
        Assert.Empty(model.SelectedDateTasks);
        Assert.Empty(model.ListItemsDueToday);
        Assert.Null(model.TodayPages.TotalCount);
        Assert.Null(model.DatePages.TotalCount);
        Assert.True(model.HasLoadError);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task WarmTransientRefreshKeepsCoherentRowsListPreviewAndIndependentDateOwner()
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        state.Summary = Task.FromResult(new TodaySummaryDto([], [], [new() { Id = 12 }], 1000, 100, "v1"));
        var model = Create(state);
        await model.RefreshAsync();
        var old = model.TodayTasks.ToArray();
        var first = true;
        state.Owner.Read = (query, page) =>
        {
            if (first) { first = false; return Task.FromException<PageDto<AgendaTaskDto>>(new HttpRequestException("Fixture outage")); }
            return ThousandRows(query, page);
        };
        await model.RefreshAsync();
        Assert.Equal(old, model.TodayTasks);
        Assert.Equal(12, Assert.Single(model.ListItemsDueToday).Id);
        Assert.Equal(1000, model.TodayPages.TotalCount);
        Assert.True(model.HasLoadError);
        await model.LoadMoreDateCommand.ExecuteAsync(null);
        Assert.Equal(100, model.SelectedDateTasks.Count);
        Assert.Equal(0, state.Owner.LegacyReads);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldDateReadCannotRestoreOldRowsAfterAccountRetirement()
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        var model = Create(state);
        await model.RefreshAsync();
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Owner.Read = (_, _) => held.Task;
        var loading = model.LoadMoreDateCommand.ExecuteAsync(null);
        state.Owner.ChangeAccount();
        held.SetResult(new(Enumerable.Range(51, 50).Select(ScheduleRow).ToArray(), "101", "v1", 1000));
        await loading.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(model.TodayTasks);
        Assert.Empty(model.SelectedDateTasks);
        Assert.Null(model.DatePages.TotalCount);
        Assert.False(model.TaskEditor.IsOpen);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task LoadedRefreshAndDelayedOldDateContinuationCannotOverwriteNewSelectedDay()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        var oldDate = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var summary = new TaskCompletionSource<TodaySummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Owner.Read = (query, page) => query.From is null ? state.Owner.First
            : page.Cursor is not null ? oldDate.Task
            : Task.FromResult(new PageDto<AgendaTaskDto>(Enumerable.Range(7001, 50).Select(ScheduleRow).ToArray(), null, "v1", 50));
        var oldRead = model.LoadMoreDateCommand.ExecuteAsync(null);
        state.Summary = summary.Task;
        var loaded = model.RefreshAsync();
        var selected = model.SelectedDate.AddDays(2);
        model.SelectedDate = selected;
        Assert.Equal(7001, model.SelectedDateTasks.First().Task.Id);
        summary.SetResult(new([], [], [], 200, 100, "v1"));
        await loaded.WaitAsync(TimeSpan.FromSeconds(3));
        oldDate.SetResult(new([ScheduleRow(99)], null, "v1", 200));
        await oldRead.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(selected.Date, model.SelectedDate.Date);
        Assert.Equal(7001, model.SelectedDateTasks.First().Task.Id);
        Assert.Equal(50, model.SelectedDateTasks.Count);
        Assert.DoesNotContain(model.SelectedDateTasks, row => row.Task.Id == 99);
        Assert.Equal(selected.Date, state.Requests.Last().Query.From!.Value.Date);
        Assert.InRange((state.Requests.Last().Query.To!.Value - state.Requests.Last().Query.From!.Value).TotalHours, 23, 25);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EitherDeniedContinuationRetiresBothCloudWindowsAndSuspendsDraft(bool today)
    {
        var state = new State();
        state.Summary = Task.FromResult(new TodaySummaryDto([], [], [new() { Id = 12 }], 200, 100, "v1"));
        var model = Create(state);
        await model.RefreshAsync();
        await model.OpenTaskAsync(model.TodayTasks[0]);
        var draft = model.TaskEditor.CurrentTask;
        draft.Title = "Protected unsent draft";
        state.Owner.Next = Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"));
        await (today ? model.LoadMoreTodayCommand : model.LoadMoreDateCommand).ExecuteAsync(null);
        Assert.Empty(model.TodayTasks);
        Assert.Empty(model.SelectedDateTasks);
        Assert.Empty(model.ListItemsDueToday);
        Assert.False(model.TaskEditor.IsOpen);
        Assert.False(model.TaskEditor.CanEdit);
        Assert.Same(draft, model.TaskEditor.CurrentTask);
        Assert.Equal("Protected unsent draft", draft.Title);
        Assert.True(model.HasLoadError);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task CloudOwnerLossClearsDisplayedTodoButLocalSessionEventsDoNot()
    {
        foreach (var cloud in new[] { true, false })
        {
            var state = new State();
            state.Owner.Cloud = cloud;
            var model = Create(state);
            model.MicrosoftTodoTasks.Add(new() { Title = "Old owner" });
            model.MicrosoftTodoTodayTasks.Add(new() { Title = "Old owner" });
            model.MicrosoftTodoImportantTasks.Add(new() { Title = "Old owner" });
            model.MicrosoftTodoUpcomingTasks.Add(new() { Title = "Old owner" });
            model.MicrosoftTodoAttentionTasks.Add(new() { Title = "Old owner" });
            state.Owner.ChangeAccount();
            Assert.Equal(cloud ? 0 : 1, model.MicrosoftTodoTasks.Count);
            Assert.Equal(cloud ? 0 : 1, model.MicrosoftTodoTodayTasks.Count);
            Assert.Equal(cloud ? 0 : 1, model.MicrosoftTodoImportantTasks.Count);
            Assert.Equal(cloud ? 0 : 1, model.MicrosoftTodoUpcomingTasks.Count);
            Assert.Equal(cloud ? 0 : 1, model.MicrosoftTodoAttentionTasks.Count);
            model.CancelAgendaReads();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EachWindowPermitsOneAutomaticConflictRebaseWithoutFullReaders(bool today)
    {
        var state = new State();
        state.Owner.Read = ThousandRows;
        var model = Create(state);
        await model.RefreshAsync();
        if (today) model.CaptureTodayTaskAnchor(40); else model.CaptureDateTaskAnchor(40);
        var command = today ? model.LoadMoreTodayCommand : model.LoadMoreDateCommand;
        var pages = today ? model.TodayPages : model.DatePages;
        var conflict = true;
        state.Owner.Read = (query, page) => conflict
            ? FailOnce() : ThousandRows(query, page, "v2");
        Task<PageDto<AgendaTaskDto>> FailOnce()
        {
            conflict = false;
            return Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.Conflict,
                "Changed", "paging_collection_changed"));
        }
        var before = state.Requests.Count;
        await command.ExecuteAsync(null);
        Assert.Equal(2, state.Requests.Count - before);
        Assert.Equal("v2", pages.CollectionVersion);
        var old = pages.Items.ToArray();
        state.Owner.Read = (_, _) => Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.Conflict,
            "Changed again", "paging_collection_changed"));
        before = state.Requests.Count;
        await command.ExecuteAsync(null);
        Assert.Equal(1, state.Requests.Count - before);
        Assert.Equal(old, pages.Items);
        Assert.True(pages.RequiresRefresh);
        Assert.Equal(0, state.Owner.LegacyReads);
        model.CancelAgendaReads();
    }

    private static Task<PageDto<AgendaTaskDto>> ThousandRows(AgendaQuery query, PageRequest page) => ThousandRows(query, page, "v1");
    private static Task<PageDto<AgendaTaskDto>> ThousandRows(AgendaQuery query, PageRequest page, string version)
    {
        var start = query.BeforeTaskId is int before ? Math.Max(1, before - 50)
            : page.Cursor is { } cursor ? int.Parse(cursor) : query.AnchorTaskId ?? 1;
        var end = query.BeforeTaskId is int exclusive ? exclusive - 1 : Math.Min(1000, start + 49);
        var rows = end < start ? [] : Enumerable.Range(start, end - start + 1).Select(ScheduleRow).ToArray();
        var next = query.BeforeTaskId.HasValue ? start > 1 ? $"before:{start}" : null : end < 1000 ? (end + 1).ToString() : null;
        return Task.FromResult(new PageDto<AgendaTaskDto>(rows, next, version, 1000,
            IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue));
    }

    private static AgendaTaskDto ScheduleRow(int id) => new()
    {
        Id = id, WorkspaceId = 3, BoardId = 2, Title = $"Task {id}", BoardName = "Board",
        DueAt = DateTimeOffset.UnixEpoch.AddMinutes(id), FinishedAt = id % 10 == 0 ? DateTimeOffset.UnixEpoch : null
    };
}
