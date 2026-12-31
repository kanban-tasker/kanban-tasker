using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class MainViewModel
{
    private readonly IBackendSessionService? _backendSession;
    private ClientBillingAccountContext? _switcherOwner;
    private string? _switcherQuery;
    private CancellationTokenSource? _switcherQueryDelay;
    private readonly DiscoveryPageWindow _switcherWindow = new();

    public event EventHandler? WorkspaceSwitcherWindowChanged;
    public event EventHandler? WorkspaceSwitcherWindowChanging;
    public long WorkspaceSwitcherViewportGeneration => _switcherWindow.Generation;
    public long WorkspaceSwitcherResetGeneration => _switcherWindow.ResetGeneration;
    public void RememberVisibleSwitcherWorkspace(int? id)
    {
        if (_switcherOwner is { } owner && _switcherQuery is { } query && IsSwitcherQueryCurrent(owner, query)
            && WorkspaceSwitcherPages.Items.Any(item => item.Id == id)) _switcherWindow.RememberVisible(id);
    }

    public ReversibleTaskWindowCollection<WorkspaceDto> WorkspaceSwitcherPages { get; } = new(item => item.Id);
    public IAsyncRelayCommand LoadMoreSwitcherWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousSwitcherWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshSwitcherWorkspacesCommand { get; private set; } = null!;
    public bool UsesPagedWorkspaceSwitcher => _backendAvailabilityService.IsCloudMode
        && _backendSession is not null && _workspaceSelectionService is IClientWorkspacePageReader;
    public string WorkspaceSwitcherResultSummary => WorkspaceSwitcherPages.TotalCount is long count
        ? $"{(WorkspaceSwitcherPages.IsAnchoredWindow ? "Window: showing" : "Showing")} {WorkspaceSwitcherItems.Count:N0} of {count:N0} matching workspaces" : string.Empty;

    private void InitializeSwitcherPaging()
    {
        LoadMoreSwitcherWorkspacesCommand = new AsyncRelayCommand(LoadMoreSwitcherWorkspacesAsync,
            () => WorkspaceSwitcherPages.CanLoadMore);
        LoadPreviousSwitcherWorkspacesCommand = new AsyncRelayCommand(LoadPreviousSwitcherWorkspacesAsync,
            () => WorkspaceSwitcherPages.CanLoadPrevious);
        RefreshSwitcherWorkspacesCommand = new AsyncRelayCommand(RefreshSwitcherWorkspacesAsync,
            () => !WorkspaceSwitcherPages.IsLoading);
        WorkspaceSwitcherPages.PropertyChanged += (_, _) =>
        {
            LoadMoreSwitcherWorkspacesCommand.NotifyCanExecuteChanged();
            LoadPreviousSwitcherWorkspacesCommand.NotifyCanExecuteChanged();
            RefreshSwitcherWorkspacesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(IsWorkspaceSwitcherEmpty));
            OnPropertyChanged(nameof(WorkspaceSwitcherResultSummary));
        };
    }

    public void CloseWorkspaceSwitcher()
    {
        _switcherQueryDelay?.Cancel();
        WorkspaceSwitcherPages.Clear();
        _switcherOwner = null;
        _switcherQuery = null;
        _switcherWindow.Reset();
        _workspaceSwitcherSearchText = string.Empty;
        OnPropertyChanged(nameof(WorkspaceSwitcherSearchText));
        WorkspaceSwitcherItems.Clear();
    }

    private ClientBillingAccountContext SwitcherOwner() => new(
        _backendSession?.GetRememberedUser()?.Id, _backendSession?.AuthenticationGeneration ?? 0);

    private bool IsSwitcherQueryCurrent(ClientBillingAccountContext owner, string query) =>
        UsesPagedWorkspaceSwitcher && owner == SwitcherOwner() && query == WorkspaceSwitcherSearchText.Trim();

    private void ResetSwitcherQuery()
    {
        var owner = SwitcherOwner();
        var query = WorkspaceSwitcherSearchText.Trim();
        if (_switcherOwner != owner || _switcherQuery != query) _switcherWindow.Reset();
        _switcherOwner = owner;
        _switcherQuery = query;
        WorkspaceSwitcherPages.Reset((window, cancellationToken) =>
            ((IClientWorkspacePageReader)_workspaceSelectionService).ReadPageAsync(
                new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<WorkspaceDto>.PageSize },
                new DiscoveryPageFilters { Query = query, Archive = "active" },
                cancellationToken, owner, window.AnchorTaskId, window.BeforeTaskId), () => IsSwitcherQueryCurrent(owner, query),
                () => new TaskWindowBookmark(_switcherWindow.VisibleId, new HashSet<int>()));
        WorkspaceSwitcherItems.Clear();
    }

    private async Task QueueSwitcherQueryAsync()
    {
        var delay = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _switcherQueryDelay, delay);
        previous?.Cancel();
        ResetSwitcherQuery();
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_switcherQueryDelay, delay))
                await LoadMoreSwitcherWorkspacesAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _switcherQueryDelay, null, delay);
            delay.Dispose();
        }
    }

    private async Task LoadMoreSwitcherWorkspacesAsync()
    {
        _switcherQueryDelay?.Cancel();
        if (!UsesPagedWorkspaceSwitcher) return;
        if (_switcherOwner is null || !IsSwitcherQueryCurrent(_switcherOwner, _switcherQuery!)) ResetSwitcherQuery();
        await WorkspaceSwitcherPages.LoadMoreAsync();
        await WorkspaceSwitcherPages.RecoverChangedWindowAsync();
        PublishSwitcherPages();
    }

    private async Task RefreshSwitcherWorkspacesAsync()
    {
        _switcherQueryDelay?.Cancel();
        if (!UsesPagedWorkspaceSwitcher) return;
        if (_switcherOwner is null || !IsSwitcherQueryCurrent(_switcherOwner, _switcherQuery!)) ResetSwitcherQuery();
        await WorkspaceSwitcherPages.RefreshFromAsync(_switcherWindow.VisibleId);
        PublishSwitcherPages();
    }

    private async Task LoadPreviousSwitcherWorkspacesAsync()
    {
        if (!UsesPagedWorkspaceSwitcher || _switcherOwner is null
            || !IsSwitcherQueryCurrent(_switcherOwner, _switcherQuery!)) return;
        await WorkspaceSwitcherPages.LoadPreviousAsync();
        await WorkspaceSwitcherPages.RecoverChangedWindowAsync();
        PublishSwitcherPages();
    }

    private void PublishSwitcherPages()
    {
        var owner = _switcherOwner;
        var query = _switcherQuery;
        if (owner is null || query is null || !IsSwitcherQueryCurrent(owner, query)) return;
        try
        {
            if (owner.AccountId is not int accountId) return;
            _backendSession!.CommitAccountState(accountId, owner.AuthenticationGeneration, () =>
            {
                if (!IsSwitcherQueryCurrent(owner, query)) throw new OperationCanceledException();
                ReconcileSwitcherRows(owner, query);
            });
        }
        catch (OperationCanceledException) when (!IsSwitcherQueryCurrent(owner, query))
        {
            CloseWorkspaceSwitcher();
        }
    }

    private void ReconcileSwitcherRows(ClientBillingAccountContext owner, string query)
    {
        WorkspaceSwitcherWindowChanging?.Invoke(this, EventArgs.Empty);
        var incoming = WorkspaceSwitcherPages.Items;
        for (var index = 0; index < incoming.Count; index++)
        {
            if (!IsSwitcherQueryCurrent(owner, query)) throw new OperationCanceledException();
            var workspace = incoming[index];
            var old = WorkspaceSwitcherItems.FirstOrDefault(item => item.Id == workspace.Id);
            var item = old is not null && ReferenceEquals(old.Workspace, workspace) ? old
                : new WorkspaceItemViewModel(workspace, workspace.Id == SelectedWorkspace?.Id);
            var oldIndex = WorkspaceSwitcherItems.IndexOf(item);
            if (oldIndex >= 0) { if (oldIndex != index) WorkspaceSwitcherItems.Move(oldIndex, index); }
            else if (index < WorkspaceSwitcherItems.Count) WorkspaceSwitcherItems[index] = item;
            else WorkspaceSwitcherItems.Add(item);
        }
        while (WorkspaceSwitcherItems.Count > incoming.Count) WorkspaceSwitcherItems.RemoveAt(WorkspaceSwitcherItems.Count - 1);
        ReconcileWorkspaceSwitcherCurrent();
        OnPropertyChanged(nameof(IsWorkspaceSwitcherEmpty));
        OnPropertyChanged(nameof(WorkspaceSwitcherResultSummary));
        _switcherWindow.Publish(WorkspaceSwitcherPages.CollectionVersion, incoming.FirstOrDefault()?.Id);
        WorkspaceSwitcherWindowChanged?.Invoke(this, EventArgs.Empty);
    }
}
