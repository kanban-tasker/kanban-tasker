using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class TaskScheduleViewModel
{
    private IBackendSessionService? _pagingSession;
    private IWorkspaceSelectionService? _pagingWorkspace;
    private KanbanApiClient? _pagingApi;
    private IApiAccessTokenProvider? _pagingTokens;
    private long _pagingGeneration;
    private long _dateGeneration;
    private bool _pagingClosed;
    private bool _includeCalendarOnRefresh = true;
    private AgendaOwner? _agendaOwner;
    private CancellationTokenSource? _summaryRequest;
    private int? _todayAnchorId;
    private int? _dateAnchorId;
    private AgendaWindowKey? _todayWindowKey;
    private AgendaWindowKey? _dateWindowKey;
    private string? _todayPublishedVersion;
    private string? _datePublishedVersion;
    private int? _todayPublishedFirstId;
    private int? _datePublishedFirstId;
    private bool _todayRecoveryUsed;
    private bool _dateRecoveryUsed;
    private sealed record AgendaWindowKey(ClientBillingAccountContext Account, int? WorkspaceId, AgendaScope Scope,
        DateTime Date, long FromUtcTicks, long ToUtcTicks, string? TimeZoneId = null);
    public event EventHandler? TodayWindowChanged;
    public event EventHandler? DateWindowChanged;

    // Home and Calendar have separate view models. Only Calendar displays the selected day.
    public void ConfigureForTodayView() => _includeCalendarOnRefresh = false;

    public bool UsesAgendaPaging => _agendaService is IClientAgendaPageReader { UsesCloudAgendaPaging: true };
    public ReversibleTaskWindowCollection<AgendaTaskDto> TodayPages { get; } = new(task => task.Id);
    public ReversibleTaskWindowCollection<AgendaTaskDto> DatePages { get; } = new(task => task.Id);
    public int? VisibleTodayTaskId => _todayAnchorId;
    public int? VisibleDateTaskId => _dateAnchorId;
    public ReversibleTaskWindowCollection<AgendaBoardSummaryDto> QuickBoardPages { get; } = new(board => board.Id);
    public System.Collections.ObjectModel.ObservableCollection<AgendaBoardSummaryDto> QuickBoards { get; } = [];
    public string QuickBoardCountText => QuickBoardPages.TotalCount is long count
        ? $"{QuickBoardPages.Items.Count:N0} of {count:N0} boards" : string.Empty;
    public IAsyncRelayCommand LoadMoreTodayCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadMoreDateCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousTodayCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousDateCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadMoreQuickBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousQuickBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshQuickBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshAgendaCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfTodayCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfDateCommand { get; private set; } = null!;

    private sealed record AgendaOwner(ClientBillingAccountContext Account, int? WorkspaceId, long Generation);

    private void InitializePaging(IBackendSessionService? session, IWorkspaceSelectionService? workspace,
        KanbanApiClient? api, IApiAccessTokenProvider? tokens)
    {
        _pagingSession = session;
        _pagingWorkspace = workspace;
        _pagingApi = api;
        _pagingTokens = tokens;
        LoadMoreTodayCommand = new AsyncRelayCommand(() => LoadMoreTodayAsync(), () => TodayPages.CanLoadMore);
        LoadMoreDateCommand = new AsyncRelayCommand(() => LoadMoreDateAsync(), () => DatePages.CanLoadMore);
        LoadPreviousTodayCommand = new AsyncRelayCommand(() => LoadMoreTodayAsync(preceding: true), () => TodayPages.CanLoadPrevious);
        LoadPreviousDateCommand = new AsyncRelayCommand(() => LoadMoreDateAsync(preceding: true), () => DatePages.CanLoadPrevious);
        LoadMoreQuickBoardsCommand = new AsyncRelayCommand(() => LoadQuickBoardWindowAsync(), () => CanReadQuickBoards && QuickBoardPages.CanLoadMore);
        LoadPreviousQuickBoardsCommand = new AsyncRelayCommand(() => LoadQuickBoardWindowAsync(preceding: true), () => CanReadQuickBoards && QuickBoardPages.CanLoadPrevious);
        RefreshQuickBoardsCommand = new AsyncRelayCommand(() => RefreshQuickBoardsAsync(_quickBoardQuery),
            () => !_quickBoardProofLoading && !QuickBoardPages.IsLoading);
        RefreshAgendaCommand = new AsyncRelayCommand(RefreshAsync, () => !IsLoading);
        StartOfTodayCommand = new AsyncRelayCommand(async () => { _todayAnchorId = null; await RefreshAsync(); });
        StartOfDateCommand = new AsyncRelayCommand(async () => { _dateAnchorId = null; await RefreshSelectedDatePageAsync(); });
        TodayPages.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TodayTaskCountText));
            LoadMoreTodayCommand.NotifyCanExecuteChanged();
            LoadPreviousTodayCommand.NotifyCanExecuteChanged();
            NotifyTodayDisplayStateChanged();
        };
        DatePages.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SelectedDateTaskCountText));
            LoadMoreDateCommand.NotifyCanExecuteChanged();
            LoadPreviousDateCommand.NotifyCanExecuteChanged();
            NotifyTodayDisplayStateChanged();
        };
        QuickBoardPages.StateChanged += (_, _) => NotifyQuickBoardState();
        if (_agendaService is not IClientAgendaPageReader) return;
        if (session is not null) session.SessionChanged += ScheduleSessionChanged;
        if (workspace is not null) workspace.SelectedWorkspaceChanged += ScheduleWorkspaceChanged;
    }

    private static string PageCountText(ReversibleTaskWindowCollection<AgendaTaskDto> pages) =>
        pages.TotalCount is long count ? pages.IsComplete && !pages.HasEarlierResults && pages.Items.Count == count
            ? $"{count:N0} {(count == 1 ? "task" : "tasks")}"
            : $"{pages.Items.Count:N0} of {count:N0} tasks"
            : pages.HasError ? "Task count unavailable" : "Loading tasks";

    private bool IsCurrent(AgendaOwner owner) => !_pagingClosed && UsesAgendaPaging
        && owner.Generation == _pagingGeneration
        && _pagingWorkspace?.CurrentWorkspaceId == owner.WorkspaceId
        && _pagingSession?.GetRememberedUser()?.Id == owner.Account.AccountId
        && _pagingSession?.AuthenticationGeneration == owner.Account.AuthenticationGeneration;

    private void CommitAgenda(AgendaOwner owner, Action commit)
    {
        if (_pagingSession is null || owner.Account.AccountId is not int accountId)
            throw new OperationCanceledException("The agenda account changed.");
        _pagingSession.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, () =>
        {
            if (!IsCurrent(owner)) throw new OperationCanceledException("The agenda destination changed.");
            commit();
        });
    }

    private AgendaQuery CreateQuery(AgendaOwner owner, DateTimeOffset date) => new()
    {
        Scope = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? AgendaScope.All : AgendaScope.Current,
        WorkspaceId = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? null : owner.WorkspaceId,
        Date = date
    };

    private async Task RefreshPagedAgendaAsync()
    {
        if (_pagingClosed) return;
        var owner = new AgendaOwner(new(_pagingSession?.GetRememberedUser()?.Id,
            _pagingSession?.AuthenticationGeneration ?? -1), _pagingWorkspace?.CurrentWorkspaceId, ++_pagingGeneration);
        _agendaOwner = owner;
        _summaryRequest?.Cancel();
        _summaryRequest?.Dispose();
        var summaryRequest = new CancellationTokenSource();
        _summaryRequest = summaryRequest;
        IsLoading = TodayTasks.Count == 0;
        LoadErrorMessage = string.Empty;
        try
        {
            if (owner.Account.AccountId is null) throw new UnauthorizedAccessException("Sign in to load your agenda.");
            var reader = (IClientAgendaPageReader)_agendaService;
            var query = CreateQuery(owner, DateTimeOffset.Now);
            var day = query.Date!.Value;
            var dayStart = new DateTimeOffset(day.Year, day.Month, day.Day, 0, 0, 0, day.Offset);
            var key = new AgendaWindowKey(owner.Account, owner.WorkspaceId, query.Scope, day.Date,
                dayStart.UtcTicks, dayStart.AddDays(1).UtcTicks);
            var sameQuery = _todayWindowKey == key && !TodayPages.IsAccessDenied;
            if (!sameQuery) _todayAnchorId = null;
            _todayWindowKey = key;
            _todayRecoveryUsed = false;
            Task<PageDto<AgendaTaskDto>> Read(TaskWindowRead window, CancellationToken token) =>
                reader.ReadTasksPageAsync("today-due", WindowQuery(query, window),
                    new() { PageSize = ReversibleTaskWindowCollection<AgendaTaskDto>.PageSize, Cursor = window.Cursor }, token, owner.Account);
            TaskWindowBookmark Bookmark() => new(_todayAnchorId, new HashSet<int>());
            if (sameQuery) TodayPages.Rebind(Read, () => IsCurrent(owner), Bookmark);
            else
            {
                TodayPages.Reset(Read, () => IsCurrent(owner), Bookmark);
                TodayTasks.Clear();
                ListItemsDueToday.Clear();
            }
            await LoadMoreTodayAsync(refresh: sameQuery);
            if (!IsCurrent(owner)) return;
            if (!TodayPages.HasError)
            {
                var summary = await reader.ReadTodaySummaryAsync(CreateQuery(owner, query.Date.Value), summaryRequest.Token, owner.Account);
                if (!IsCurrent(owner)) return;
                var todo = BuildMicrosoftTodoSnapshot();
                CommitAgenda(owner, () =>
                {
                    ListItemsDueToday.Clear();
                    foreach (var item in summary.ListItemsDueToday) ListItemsDueToday.Add(item);
                    ApplyMicrosoftTodoSnapshot(todo);
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (KanbanApiException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.PaymentRequired or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound)
        {
            if (IsCurrent(owner)) RetireDeniedAgenda($"Agenda could not load. {ex.Message}");
        }
        catch (Exception ex) { if (IsCurrent(owner)) LoadErrorMessage = $"Agenda could not load. {ex.Message}"; }
        finally
        {
            if (IsCurrent(owner))
            {
                if (_includeCalendarOnRefresh) await RefreshSelectedDatePageAsync();
                if (IsCurrent(owner))
                {
                    IsLoading = false;
                    NotifyTodayDisplayStateChanged();
                }
            }
        }
    }

    private async Task RefreshSelectedDatePageAsync()
    {
        if (_agendaOwner is not { } owner || !IsCurrent(owner)) return;
        if (SelectedDate.Date == DateTime.MaxValue.Date)
        {
            DatePages.Clear();
            SelectedDateTasks.Clear();
            LoadErrorMessage = "Select an earlier calendar date.";
            return;
        }
        var version = ++_dateGeneration;
        var query = CreateQuery(owner, SelectedDate);
        query.TimeZoneId = TimeZoneInfo.Local.Id;
        query.From = new DateTimeOffset(SelectedDate.Year, SelectedDate.Month, SelectedDate.Day, 0, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(SelectedDate.Date));
        var nextDate = SelectedDate.Date.AddDays(1);
        query.To = new DateTimeOffset(nextDate, TimeZoneInfo.Local.GetUtcOffset(nextDate));
        var key = new AgendaWindowKey(owner.Account, owner.WorkspaceId, query.Scope, SelectedDate.Date,
            query.From.Value.UtcTicks, query.To.Value.UtcTicks, query.TimeZoneId);
        var sameQuery = _dateWindowKey == key && !DatePages.IsAccessDenied;
        if (!sameQuery) _dateAnchorId = null;
        _dateWindowKey = key;
        _dateRecoveryUsed = false;
        Task<PageDto<AgendaTaskDto>> Read(TaskWindowRead window, CancellationToken token) =>
            ((IClientAgendaPageReader)_agendaService).ReadTasksPageAsync("calendar", WindowQuery(query, window),
                new() { PageSize = ReversibleTaskWindowCollection<AgendaTaskDto>.PageSize, Cursor = window.Cursor }, token, owner.Account);
        TaskWindowBookmark Bookmark() => new(_dateAnchorId, new HashSet<int>());
        if (sameQuery) DatePages.Rebind(Read, () => version == _dateGeneration && IsCurrent(owner), Bookmark);
        else
        {
            DatePages.Reset(Read, () => version == _dateGeneration && IsCurrent(owner), Bookmark);
            SelectedDateTasks.Clear();
        }
        await LoadMoreDateAsync(refresh: sameQuery);
    }

    private static AgendaQuery WindowQuery(AgendaQuery query, TaskWindowRead window) => new()
    {
        Scope = query.Scope, WorkspaceId = query.WorkspaceId, Date = query.Date, From = query.From, To = query.To,
        TimeZoneId = query.TimeZoneId, AnchorTaskId = window.AnchorTaskId, BeforeTaskId = window.BeforeTaskId
    };

    private async Task LoadMoreTodayAsync(bool preceding = false, bool refresh = false)
    {
        var owner = _agendaOwner;
        if (refresh) await TodayPages.RefreshFromAsync(_todayAnchorId);
        else if (preceding) await TodayPages.LoadPreviousAsync();
        else await TodayPages.LoadMoreAsync();
        if (owner is null || !IsCurrent(owner)) return;
        if (!_todayRecoveryUsed && TodayPages.RequiresRefresh && TodayPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict)
        {
            _todayRecoveryUsed = true;
            await TodayPages.RefreshFromAsync(_todayAnchorId, refillRetained: false);
        }
        if (!IsCurrent(owner)) return;
        if (TodayPages.IsAccessDenied) { RetireDeniedAgenda(TodayPages.Error); return; }
        try
        {
            CommitAgenda(owner, () =>
            {
                ReconcileRows(TodayTasks, TodayPages.Items);
                if (!string.IsNullOrEmpty(TodayPages.Error)) LoadErrorMessage = TodayPages.Error;
                NotifyTodayDisplayStateChanged();
                NotifyWindowChanged(TodayPages, ref _todayPublishedVersion, ref _todayPublishedFirstId, TodayWindowChanged);
            });
        }
        catch (OperationCanceledException) { }
    }

    private async Task LoadMoreDateAsync(bool preceding = false, bool refresh = false)
    {
        var owner = _agendaOwner;
        var version = _dateGeneration;
        if (refresh) await DatePages.RefreshFromAsync(_dateAnchorId);
        else if (preceding) await DatePages.LoadPreviousAsync();
        else await DatePages.LoadMoreAsync();
        if (owner is null || !IsCurrent(owner) || version != _dateGeneration) return;
        if (!_dateRecoveryUsed && DatePages.RequiresRefresh && DatePages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict)
        {
            _dateRecoveryUsed = true;
            await DatePages.RefreshFromAsync(_dateAnchorId, refillRetained: false);
        }
        if (!IsCurrent(owner) || version != _dateGeneration) return;
        if (DatePages.IsAccessDenied) { RetireDeniedAgenda(DatePages.Error); return; }
        try
        {
            CommitAgenda(owner, () =>
            {
                if (version != _dateGeneration) return;
                ReconcileRows(SelectedDateTasks, DatePages.Items);
                if (!string.IsNullOrEmpty(DatePages.Error)) LoadErrorMessage = DatePages.Error;
                NotifyTodayDisplayStateChanged();
                NotifyWindowChanged(DatePages, ref _datePublishedVersion, ref _datePublishedFirstId, DateWindowChanged);
            });
        }
        catch (OperationCanceledException) { }
    }

    private static void ReconcileRows(System.Collections.ObjectModel.ObservableCollection<TaskCalendarItem> rows,
        IEnumerable<AgendaTaskDto> source)
    {
        var tasks = source.ToArray();
        var ids = tasks.Select(task => task.Id).ToHashSet();
        for (var index = rows.Count - 1; index >= 0; index--)
            if (!ids.Contains(rows[index].Task.Id)) rows.RemoveAt(index);
        for (var index = 0; index < tasks.Length; index++)
        {
            var task = tasks[index];
            var existing = rows.FirstOrDefault(row => ReferenceEquals(row.Task, task));
            if (existing is not null)
            {
                var old = rows.IndexOf(existing);
                if (old != index) rows.Move(old, index);
                continue;
            }
            var replaced = rows.FirstOrDefault(row => row.Task.Id == task.Id);
            if (replaced is not null) rows.Remove(replaced);
            rows.Insert(index, new(task, task.BoardName, task.WorkspaceName));
        }
    }

    private void RetireDeniedAgenda(string message)
    {
        ClearOwnedAgenda(clearTodo: false, closeEditor: false);
        SelectedTask = null;
        TaskEditor.SuspendForAccessLoss();
        LoadErrorMessage = message;
    }

    private void NotifyWindowChanged(ReversibleTaskWindowCollection<AgendaTaskDto> pages,
        ref string? publishedVersion, ref int? publishedFirstId, EventHandler? changed)
    {
        var firstId = pages.Items.FirstOrDefault()?.Id;
        var newWindow = publishedVersion != pages.CollectionVersion || publishedFirstId != firstId;
        publishedVersion = pages.CollectionVersion;
        publishedFirstId = firstId;
        if (newWindow) changed?.Invoke(this, EventArgs.Empty);
    }

    public void CaptureTodayTaskAnchor(int? taskId)
    {
        if (UsesAgendaPaging)
            _todayAnchorId = taskId is int id && TodayTasks.Any(row => row.Task.Id == id) ? id : null;
    }

    public void CaptureDateTaskAnchor(int? taskId)
    {
        if (UsesAgendaPaging)
            _dateAnchorId = taskId is int id && SelectedDateTasks.Any(row => row.Task.Id == id) ? id : null;
    }

    private void ScheduleSessionChanged(object? sender, BackendSessionChangedEventArgs args)
    {
        if (!UsesAgendaPaging && _agendaOwner is null) return;
        if (_agendaOwner is { } owner && IsCurrent(owner)) return;
        ClearOwnedAgenda();
    }

    private void ScheduleWorkspaceChanged(object? sender, EventArgs args)
    {
        if (!UsesAgendaPaging && _agendaOwner is null) return;
        if (_agendaOwner is { } owner && owner.WorkspaceId == _pagingWorkspace?.CurrentWorkspaceId && UsesAgendaPaging) return;
        ClearOwnedAgenda();
    }

    private void ClearOwnedAgenda(bool clearTodo = true, bool closeEditor = true)
    {
        _todayWindowKey = _dateWindowKey = null;
        _todayAnchorId = _dateAnchorId = null;
        _pagingGeneration++;
        _dateGeneration++;
        _agendaOwner = null;
        _summaryRequest?.Cancel();
        _summaryRequest?.Dispose();
        _summaryRequest = null;
        TodayPages.Clear();
        DatePages.Clear();
        CancelQuickBoardReads();
        ClearAgendaCollections();
        if (clearTodo) ApplyMicrosoftTodoSnapshot(new([], [], [], [], []));
        SelectedTask = null;
        if (closeEditor) TaskEditor.CloseCommand.Execute(null);
        IsLoading = false;
    }

    public void CancelAgendaReads()
    {
        _pagingClosed = true;
        ClearOwnedAgenda();
        if (_pagingSession is not null) _pagingSession.SessionChanged -= ScheduleSessionChanged;
        if (_pagingWorkspace is not null) _pagingWorkspace.SelectedWorkspaceChanged -= ScheduleWorkspaceChanged;
    }
}
