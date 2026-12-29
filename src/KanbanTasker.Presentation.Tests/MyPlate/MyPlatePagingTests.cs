using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MyPlatePagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClockUpdatesRetainedRowsWithoutReadingOrReplacingAgendaState(bool cloud)
    {
        var state = new Fixture { Cloud = cloud };
        var model = Create(state);
        await model.RefreshAsync();
        var rows = model.Tasks.ToArray();
        var reads = state.Requests.Count;
        var legacyReads = state.LegacyReads;
        model.SelectedTask = rows[0];
        var editor = model.TaskEditor.CurrentTask;
        var changed = new List<(object? Sender, string? Property)>();
        foreach (var row in rows)
            row.PropertyChanged += (sender, args) => changed.Add((sender, args.PropertyName));

        model.UpdateTimeStatus();

        Assert.All(rows, row =>
        {
            Assert.Contains((row, nameof(row.IsOverdue)), changed);
            Assert.Contains((row, nameof(row.TimeRemaining)), changed);
        });
        Assert.Equal(rows.Length * 2, changed.Count);
        Assert.Equal(rows, model.Tasks);
        Assert.Same(rows[0], model.SelectedTask);
        Assert.Same(editor, model.TaskEditor.CurrentTask);
        Assert.Equal(reads, state.Requests.Count);
        Assert.Equal(legacyReads, state.LegacyReads);
        Assert.False(model.IsLoading);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task CloudQueryDoesNotReuseLegacyNameBasedBoardState()
    {
        var state = new Fixture();
        var model = Create(state);
        model.Boards.Add(new BoardDto { Id = 4321, Name = "Old local board" });
        model.SelectedBoard = "Old local board";
        await model.RefreshAsync();
        Assert.All(state.Requests, request => Assert.Null(request.Query.BoardId));
        Assert.Equal("2 of 200 matching tasks", model.TaskResultSummary);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task CloudSessionEventsDoNotClearLocalMyPlateState()
    {
        var state = new Fixture { Cloud = false };
        var model = Create(state);
        await model.RefreshAsync();
        state.ChangeAccount();
        state.ChangeWorkspace();
        Assert.Equal(4, Assert.Single(model.Tasks).Task.Id);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task FirstPageAndExplicitMorePreserveServerOrderAndGlobalCount()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal([9, 1], model.Tasks.Select(item => item.Task.Id));
        Assert.Equal("2 of 200 matching tasks", model.TaskResultSummary);
        Assert.Single(state.Requests);
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal([9, 1, 7], model.Tasks.Select(item => item.Task.Id));
        Assert.Equal("next", state.Requests[1].Page.Cursor);
        Assert.Equal(0, state.LegacyReads);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task QueryChangeCancelsLateResultsAndSearchesCompleteDataset()
    {
        var state = new Fixture();
        var model = Create(state);
        var delayed = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        state.First = delayed.Task;
        var old = model.RefreshAsync();
        state.First = Task.FromResult(new PageDto<AgendaTaskDto>([Row(777)], null, "v2", 1));
        model.Query = "Beyond first page";
        delayed.SetResult(new([Row(888)], null, "old", 1));
        await old;
        Assert.Equal(777, Assert.Single(model.Tasks).Task.Id);
        Assert.Equal("Beyond first page", state.Requests.Last().Query.Query);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task PageFailureKeepsRowsAndOffersRetryWithoutLegacyRead()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        state.Next = Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "private upstream detail"));
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Tasks.Count);
        Assert.True(model.HasLoadError);
        Assert.DoesNotContain("private", model.LoadErrorMessage);
        Assert.True(model.LoadMoreTasksCommand.CanExecute(null));
        state.Next = Task.FromResult(new PageDto<AgendaTaskDto>([Row(7)], null, "v1"));
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal(3, model.Tasks.Count);
        Assert.False(model.HasLoadError);
        Assert.Equal(0, state.LegacyReads);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LatePageCannotCrossAccountOrWorkspaceBoundary(bool account)
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        var delayed = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        state.Next = delayed.Task;
        var more = model.LoadMoreTasksCommand.ExecuteAsync(null);
        if (account) state.ChangeAccount(); else state.ChangeWorkspace();
        delayed.SetResult(new([Row(777)], null, "v1"));
        await more;
        Assert.Empty(model.Tasks);
        Assert.False(model.IsLoading);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task ClosedViewRejectsLatePage()
    {
        var state = new Fixture();
        var model = Create(state);
        var delayed = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        state.First = delayed.Task;
        var load = model.RefreshAsync();
        model.CancelAgendaReads();
        delayed.SetResult(new([Row(777)], null, "v1"));
        await load;
        Assert.Empty(model.Tasks);
    }

    [Fact]
    public async Task LocalModeRetainsLegacyAgenda()
    {
        var state = new Fixture { Cloud = false };
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal(1, state.LegacyReads);
        Assert.Empty(state.Requests);
        Assert.Equal(4, Assert.Single(model.Tasks).Task.Id);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task DeniedContinuationHidesEditorAndPreservesUnsentDraft()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        await model.OpenTaskAsync(model.Tasks[0]);
        var draft = model.TaskEditor.CurrentTask;
        draft.Title = "Unsent draft";
        Assert.True(model.TaskEditor.IsOpen);
        state.Next = Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"));
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Empty(model.Tasks);
        Assert.Null(model.SelectedTask);
        Assert.False(model.TaskEditor.IsOpen);
        Assert.False(model.TaskEditor.CanEdit);
        Assert.Same(draft, model.TaskEditor.CurrentTask);
        Assert.Equal("Unsent draft", draft.Title);
        model.CancelAgendaReads();
    }

    private static MyPlateViewModel Create(Fixture state)
    {
        var workspace = Proxy<IWorkspaceSelectionService>(state);
        var backend = Proxy<IBackendSessionService>(state);
        var tasks = Proxy<ITaskServices>(state);
        var boards = Proxy<IBoardServices>(state);
        var editor = new AgendaTaskEditorViewModel(tasks, boards, Proxy<ITagServices>(state), workspace,
            Proxy<IBackendAvailabilityService>(state), new KanbanApiClient(new HttpClient()), Proxy<INavigationService>(state), backend);
        return new(boards, tasks, Proxy<IPagedAgenda>(state), Proxy<ISettingsService>(state), editor, backend, workspace);
    }

    private static T Proxy<T>(Fixture state) where T : class
    {
        var result = DispatchProxy.Create<T, FixtureProxy>();
        ((FixtureProxy)(object)result).State = state;
        return result;
    }

    public interface IPagedAgenda : IAgendaService, IClientAgendaPageReader;
    private static AgendaTaskDto Row(int id) => new() { Id = id, BoardId = 2, WorkspaceId = 3, Title = $"Task {id}", BoardName = "Board" };

    public sealed class Fixture
    {
        public bool Cloud { get; set; } = true;
        public int AccountId { get; private set; } = 7;
        public int WorkspaceId { get; private set; } = 3;
        public long AuthGeneration { get; private set; }
        public EventHandler? WorkspaceChanged;
        public EventHandler<BackendSessionChangedEventArgs>? SessionChanged;
        public List<(AgendaQuery Query, PageRequest Page)> Requests { get; } = [];
        public int LegacyReads { get; set; }
        public Func<AgendaQuery, PageRequest, Task<PageDto<AgendaTaskDto>>>? Read { get; set; }
        public List<int?> Anchors { get; } = [];
        public Task<PageDto<AgendaTaskDto>> First { get; set; } = Task.FromResult(new PageDto<AgendaTaskDto>([Row(9), Row(1)], "next", "v1", 200));
        public Task<PageDto<AgendaTaskDto>> Next { get; set; } = Task.FromResult(new PageDto<AgendaTaskDto>([Row(7)], null, "v1"));
        public void ChangeAccount() { AccountId = 99; AuthGeneration++; SessionChanged?.Invoke(this, null!); }
        public void ChangeWorkspace() { WorkspaceId = 99; WorkspaceChanged?.Invoke(this, EventArgs.Empty); }
    }

    public class FixtureProxy : DispatchProxy
    {
        public Fixture State { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "add_SelectedWorkspaceChanged": State.WorkspaceChanged += (EventHandler)args![0]!; return null;
                case "remove_SelectedWorkspaceChanged": State.WorkspaceChanged -= (EventHandler)args![0]!; return null;
                case "add_SessionChanged": State.SessionChanged += (EventHandler<BackendSessionChangedEventArgs>)args![0]!; return null;
                case "remove_SessionChanged": State.SessionChanged -= (EventHandler<BackendSessionChangedEventArgs>)args![0]!; return null;
                case "CommitAccountState":
                    if ((int)args![0]! != State.AccountId || (long)args[1]! != State.AuthGeneration) throw new OperationCanceledException();
                    ((Action)args[2]!)(); return null;
                case "ReadTasksPageAsync":
                    var page = (PageRequest)args![2]!;
                    State.Requests.Add(((AgendaQuery)args[1]!, page));
                    State.Anchors.Add(((AgendaQuery)args[1]!).AnchorTaskId);
                    if (State.Read is not null) return State.Read((AgendaQuery)args[1]!, page);
                    return page.Cursor is null ? State.First : State.Next;
                case "GetMyPlateAsync": State.LegacyReads++; return Task.FromResult(new MyPlateAgendaDto { Tasks = [Row(4)] });
                case "GetRememberedUser": return new AuthUserDto { Id = State.AccountId };
                case "get_AuthenticationGeneration": return State.AuthGeneration;
                case "get_CurrentWorkspaceId": return State.WorkspaceId;
                case "get_IsLoaded": return true;
                case "get_UsesCloudAgendaPaging": case "get_IsCloudMode": return State.Cloud;
                case "Get": return false;
                case "GetTags": return new List<TaskTagDto>();
                default: return null;
            }
        }
    }
}
