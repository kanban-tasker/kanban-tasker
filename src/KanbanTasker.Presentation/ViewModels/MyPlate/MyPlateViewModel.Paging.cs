using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class MyPlateViewModel
{
    private IBackendSessionService? _pageSession;
    private IWorkspaceSelectionService? _pageWorkspace;
    private long _pageGeneration;
    private long _workspaceGeneration;
    private bool _pageViewClosed;
    private ClientBillingAccountContext? _pageAccount;
    private int? _pageWorkspaceId;
    private int? _visibleTaskId;
    private MyPlatePageKey? _pageKey;
    private string? _publishedWindowVersion;
    private bool _automaticRecoveryUsed;
    private int? _publishedWindowFirstId;
    public event EventHandler? TaskWindowChanged;
    private sealed record MyPlatePageKey(ClientBillingAccountContext Account, int? WorkspaceId, AgendaScope Scope,
        string Query, bool IncludeArchived, string Priority, int? BoardId);

    public ReversibleTaskWindowCollection<AgendaTaskDto> TaskPages { get; } = new(task => task.Id);
    public int? VisibleTaskId => _visibleTaskId;
    public bool UsesAgendaPaging => _agendaService is IClientAgendaPageReader { UsesCloudAgendaPaging: true };
    public string TaskResultSummary => TaskPages.TotalCount is long total
        ? (TaskPages.IsAnchoredWindow ? "From your previous position: " : string.Empty) + $"{TaskPages.Items.Count:N0} of {total:N0} matching tasks" : string.Empty;
    public IAsyncRelayCommand LoadMoreTasksCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousTasksCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshTasksCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfTasksCommand { get; private set; } = null!;

    private void InitializePaging(IBackendSessionService? session, IWorkspaceSelectionService? workspace)
    {
        _pageSession = session;
        _pageWorkspace = workspace;
        LoadMoreTasksCommand = new AsyncRelayCommand(() => LoadMoreTasksAsync(), () => TaskPages.CanLoadMore);
        LoadPreviousTasksCommand = new AsyncRelayCommand(() => LoadMoreTasksAsync(preceding: true), () => TaskPages.CanLoadPrevious);
        RefreshTasksCommand = new AsyncRelayCommand(RefreshPagedTasksAsync, () => !TaskPages.IsLoading);
        StartOfTasksCommand = new AsyncRelayCommand(async () => { _visibleTaskId = null; await RefreshPagedTasksAsync(); });
        TaskPages.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TaskResultSummary));
            LoadMoreTasksCommand.NotifyCanExecuteChanged();
            LoadPreviousTasksCommand.NotifyCanExecuteChanged();
            RefreshTasksCommand.NotifyCanExecuteChanged();
        };
        if (_agendaService is not IClientAgendaPageReader) return;
        if (session is not null) session.SessionChanged += AgendaSessionChanged;
        if (workspace is not null) workspace.SelectedWorkspaceChanged += AgendaWorkspaceChanged;
    }

    private async Task RefreshPagedTasksAsync()
    {
        if (_pageViewClosed || !UsesAgendaPaging) return;
        var generation = ++_pageGeneration;
        var workspaceGeneration = _workspaceGeneration;
        var account = new ClientBillingAccountContext(_pageSession?.GetRememberedUser()?.Id,
            _pageSession?.AuthenticationGeneration ?? -1);
        var workspaceId = _pageWorkspace?.CurrentWorkspaceId;
        _pageAccount = account;
        _pageWorkspaceId = workspaceId;
        bool IsCurrent() => !_pageViewClosed && generation == _pageGeneration
            && workspaceGeneration == _workspaceGeneration && UsesAgendaPaging
            && _pageWorkspace?.CurrentWorkspaceId == workspaceId
            && _pageSession?.GetRememberedUser()?.Id == account.AccountId
            && _pageSession?.AuthenticationGeneration == account.AuthenticationGeneration;

        IsLoading = Tasks.Count == 0;
        LoadErrorMessage = string.Empty;
        if (account.AccountId is null || _pageSession is null)
        {
            ClearTasks();
            LoadErrorMessage = "Sign in to load your cloud agenda.";
            IsLoading = false;
            return;
        }
        var query = new AgendaQuery
        {
            Scope = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? AgendaScope.All : AgendaScope.Current,
            WorkspaceId = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? null : workspaceId,
            Query = Query.Trim(),
            IncludeArchived = IncludeArchived,
            Priority = SelectedPriority == "All" ? string.Empty : SelectedPriority
        };
        // This view has no board selector. Legacy/local catalog state is not an
        // authorized cloud selection and must not silently narrow the server query.
        var reader = (IClientAgendaPageReader)_agendaService;
        var key = new MyPlatePageKey(account, workspaceId, query.Scope, query.Query, query.IncludeArchived, query.Priority, query.BoardId);
        var sameQuery = _pageKey == key && !TaskPages.IsAccessDenied;
        _automaticRecoveryUsed = false;
        if (!sameQuery) _visibleTaskId = null;
        _pageKey = key;
        Task<PageDto<AgendaTaskDto>> Read(TaskWindowRead window, CancellationToken token) =>
            reader.ReadTasksPageAsync("my-plate", new AgendaQuery
        {
            Scope = query.Scope, WorkspaceId = query.WorkspaceId, Query = query.Query,
            IncludeArchived = query.IncludeArchived, Priority = query.Priority,
            AnchorTaskId = window.AnchorTaskId, BeforeTaskId = window.BeforeTaskId
        }, new PageRequest { PageSize = ReversibleTaskWindowCollection<AgendaTaskDto>.PageSize, Cursor = window.Cursor }, token, account);
        // Editable details are a separate owner; an off-window draft must not block adjacent reads.
        TaskWindowBookmark Bookmark() => new(_visibleTaskId, new HashSet<int>());
        if (sameQuery) TaskPages.Rebind(Read, IsCurrent, Bookmark);
        else
        {
            TaskPages.Reset(Read, IsCurrent, Bookmark);
            ClearTasks();
        }
        await LoadMoreTasksAsync(refresh: sameQuery);
        if (IsCurrent()) IsLoading = false;
    }

    private async Task LoadMoreTasksAsync(bool preceding = false, bool refresh = false)
    {
        if (_pageViewClosed) return;
        var generation = _pageGeneration;
        var workspaceGeneration = _workspaceGeneration;
        var accountId = _pageSession?.GetRememberedUser()?.Id;
        var authenticationGeneration = _pageSession?.AuthenticationGeneration;
        if (refresh) await TaskPages.RefreshFromAsync(_visibleTaskId);
        else if (preceding) await TaskPages.LoadPreviousAsync();
        else await TaskPages.LoadMoreAsync();
        if (generation == _pageGeneration && workspaceGeneration == _workspaceGeneration
            && !_automaticRecoveryUsed && TaskPages.RequiresRefresh && TaskPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict)
        {
            _automaticRecoveryUsed = true;
            await TaskPages.RefreshFromAsync(_visibleTaskId, refillRetained: false);
        }
        if (_pageViewClosed || generation != _pageGeneration || workspaceGeneration != _workspaceGeneration) return;
        if (_pageSession is null || accountId is not int id || authenticationGeneration is not long authGeneration) return;
        try
        {
            _pageSession.CommitAccountState(id, authGeneration, () =>
            {
                if (!UsesAgendaPaging || generation != _pageGeneration || workspaceGeneration != _workspaceGeneration)
                    throw new OperationCanceledException();
                ReconcilePagedTasks();
                LoadErrorMessage = TaskPages.Error;
            });
        }
        catch (OperationCanceledException) { ClearAgendaPages(); }
    }

    private void ReconcilePagedTasks()
    {
        if (TaskPages.IsAccessDenied)
        {
            ClearTasks();
            SelectedTask = null;
            TaskEditor.SuspendForAccessLoss();
            return;
        }
        var selectedId = SelectedTask?.Task.Id;
        var ids = TaskPages.Items.Select(task => task.Id).ToHashSet();
        for (var index = Tasks.Count - 1; index >= 0; index--)
            if (!ids.Contains(Tasks[index].Task.Id)) Tasks.RemoveAt(index);
        for (var index = 0; index < TaskPages.Items.Count; index++)
        {
            var task = TaskPages.Items[index];
            var existing = Tasks.FirstOrDefault(item => item.Task.Id == task.Id);
            if (existing is not null && ReferenceEquals(existing.Task, task))
            {
                var oldIndex = Tasks.IndexOf(existing);
                if (oldIndex != index) Tasks.Move(oldIndex, index);
                continue;
            }
            if (existing is not null) Tasks.Remove(existing);
            Tasks.Insert(index, new TaskCalendarItem(task, task.BoardName, task.WorkspaceName));
        }
        // The editor owns its complete, potentially unsaved task independently of these rows.
        if (selectedId is int selected) SelectedTask = Tasks.FirstOrDefault(item => item.Task.Id == selected) ?? SelectedTask;
        NotifyTaskDisplayStateChanged();
        var firstId = TaskPages.Items.FirstOrDefault()?.Id;
        var windowChanged = _publishedWindowVersion != TaskPages.CollectionVersion || _publishedWindowFirstId != firstId;
        _publishedWindowVersion = TaskPages.CollectionVersion;
        _publishedWindowFirstId = firstId;
        if (windowChanged) TaskWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AgendaSessionChanged(object? sender, BackendSessionChangedEventArgs args)
    {
        if (!UsesAgendaPaging && _pageAccount is null) return;
        if (_pageAccount is { } account && account.AccountId == _pageSession?.GetRememberedUser()?.Id
            && account.AuthenticationGeneration == _pageSession?.AuthenticationGeneration && UsesAgendaPaging) return;
        ClearAgendaPages();
    }

    private void AgendaWorkspaceChanged(object? sender, EventArgs args)
    {
        if (!UsesAgendaPaging && _pageAccount is null) return;
        if (_pageWorkspaceId == _pageWorkspace?.CurrentWorkspaceId && UsesAgendaPaging) return;
        _workspaceGeneration++;
        ClearAgendaPages();
    }

    private void ClearAgendaPages()
    {
        _pageKey = null;
        _visibleTaskId = null;
        _pageGeneration++;
        _pageAccount = null;
        TaskPages.Clear();
        ClearTasks();
        SelectedTask = null;
        TaskEditor.CloseCommand.Execute(null);
        IsLoading = false;
    }

    public void CaptureVisibleTask(int? taskId)
    {
        if (!UsesAgendaPaging) return;
        _visibleTaskId = taskId is int id && Tasks.Any(row => row.Task.Id == id) ? id : null;
    }

    public void CancelAgendaReads()
    {
        _pageViewClosed = true;
        ClearAgendaPages();
        if (_agendaService is not IClientAgendaPageReader) return;
        if (_pageSession is not null) _pageSession.SessionChanged -= AgendaSessionChanged;
        if (_pageWorkspace is not null) _pageWorkspace.SelectedWorkspaceChanged -= AgendaWorkspaceChanged;
    }
}
