using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class WorkspacesViewModel
{
    private CatalogOwner? _pageOwner;
    private CancellationTokenSource? _queryDelay;
    private string? _pageQuery;
    private bool _pageArchived;
    private readonly DiscoveryPageWindow _workspaceWindow = new();

    public event EventHandler? WorkspaceWindowChanged;
    public event EventHandler? WorkspaceWindowChanging;
    public long WorkspaceViewportGeneration => _workspaceWindow.Generation;
    public long WorkspaceWindowResetGeneration => _workspaceWindow.ResetGeneration;
    public void RememberVisibleWorkspace(int? id)
    {
        if (IsPagedQueryCurrent() && WorkspacePages.Items.Any(item => item.Id == id))
            _workspaceWindow.RememberVisible(id);
    }

    public ReversibleTaskWindowCollection<WorkspaceDto> WorkspacePages { get; } = new(item => item.Id);
    public IAsyncRelayCommand LoadMoreWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshWorkspacePagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfWorkspacesCommand { get; private set; } = null!;
    public bool UsesPagedCatalog => CaptureOwner().Mode == WorkspaceDataMode.Cloud
        && _workspaceSelectionService is IClientWorkspacePageReader;
    public string WorkspaceResultSummary => WorkspacePages.TotalCount is long count
        ? $"{(WorkspacePages.IsAnchoredWindow ? "Window: showing" : "Showing")} {VisibleWorkspaces.Count:N0} of {count:N0} matching workspaces"
        : WorkspacePages.IsLoading ? "Loading workspaces…" : string.Empty;

    private void InitializePaging()
    {
        LoadMoreWorkspacesCommand = new AsyncRelayCommand(LoadMoreWorkspacesAsync, () => WorkspacePages.CanLoadMore);
        LoadPreviousWorkspacesCommand = new AsyncRelayCommand(LoadPreviousWorkspacesAsync, () => WorkspacePages.CanLoadPrevious);
        RefreshWorkspacePagesCommand = new AsyncRelayCommand(ReloadPagedCatalogAsync, () => !WorkspacePages.IsLoading);
        StartOfWorkspacesCommand = new AsyncRelayCommand(async () =>
        {
            _workspaceWindow.Reset();
            await ReloadPagedCatalogAsync();
        }, () => !WorkspacePages.IsLoading);
        WorkspacePages.PropertyChanged += (_, _) =>
        {
            LoadMoreWorkspacesCommand.NotifyCanExecuteChanged();
            LoadPreviousWorkspacesCommand.NotifyCanExecuteChanged();
            RefreshWorkspacePagesCommand.NotifyCanExecuteChanged();
            StartOfWorkspacesCommand.NotifyCanExecuteChanged();
            NotifyPagedCatalogState();
        };
    }

    private async Task QueuePagedQueryAsync()
    {
        var delay = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _queryDelay, delay);
        previous?.Cancel();
        ResetPagedQuery();
        PublishPagedRows();
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_queryDelay, delay))
                await LoadMoreWorkspacesAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _queryDelay, null, delay);
            delay.Dispose();
        }
    }

    private void ResetPagedQuery()
    {
        var owner = CaptureOwner();
        var query = SearchText.Trim();
        var archived = ShowArchived;
        if (!IsPagedQueryCurrent()) _workspaceWindow.Reset();
        _pageOwner = owner;
        _pageQuery = query;
        _pageArchived = archived;
        _displayOwner = owner;
        WorkspacePages.Reset((window, cancellationToken) =>
        {
            VerifyOwner(owner);
            return ((IClientWorkspacePageReader)_workspaceSelectionService).ReadPageAsync(
                new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<WorkspaceDto>.PageSize },
                new DiscoveryPageFilters { Query = query, Archive = archived ? "archived" : "active" },
                cancellationToken, new(owner.AccountId, owner.Generation), window.AnchorTaskId, window.BeforeTaskId);
        }, () => !_disposed && owner == CaptureOwner()
            && query == SearchText.Trim() && archived == ShowArchived,
            () => new TaskWindowBookmark(_workspaceWindow.VisibleId, new HashSet<int>()));
        SetStatus(string.Empty);
    }

    private bool IsPagedQueryCurrent() => _pageOwner == CaptureOwner()
        && _pageQuery == SearchText.Trim() && _pageArchived == ShowArchived;

    private async Task ReloadPagedCatalogAsync()
    {
        _queryDelay?.Cancel();
        if (_disposed || !UsesPagedCatalog) return;
        if (IsPagedQueryCurrent()) await WorkspacePages.RefreshFromAsync(_workspaceWindow.VisibleId);
        else
        {
            ResetPagedQuery();
            await WorkspacePages.LoadMoreAsync();
        }
        PublishPagedRows();
    }

    private async Task LoadMoreWorkspacesAsync()
    {
        if (_disposed || !UsesPagedCatalog) return;
        if (!IsPagedQueryCurrent()) ResetPagedQuery();
        await WorkspacePages.LoadMoreAsync();
        await WorkspacePages.RecoverChangedWindowAsync();
        PublishPagedRows();
    }

    private async Task LoadPreviousWorkspacesAsync()
    {
        if (_disposed || !UsesPagedCatalog || !IsPagedQueryCurrent()) return;
        await WorkspacePages.LoadPreviousAsync();
        await WorkspacePages.RecoverChangedWindowAsync();
        PublishPagedRows();
    }

    private void PublishPagedRows()
    {
        if (_disposed || !IsPagedQueryCurrent()) return;
        var owner = _pageOwner!;
        try
        {
            if (_backendSession is not null && owner.AccountId is int accountId)
                _backendSession.CommitAccountState(accountId, owner.Generation, () => ApplyPagedRows(owner));
            else ApplyPagedRows(owner);
        }
        catch (OperationCanceledException) when (owner != CaptureOwner())
        {
            ClearObsoletePageState();
            ClearObsoleteDisplay();
        }
    }

    private void ApplyPagedRows(CatalogOwner owner)
    {
        VerifyOwner(owner);
        WorkspaceWindowChanging?.Invoke(this, EventArgs.Empty);
        var selectedId = _workspaceSelectionService.CurrentWorkspaceId;
        var incoming = WorkspacePages.Items;
        // Preserve stable item objects/selection when their complete workspace DTO is unchanged.
        for (var index = 0; index < incoming.Count; index++)
        {
            VerifyOwner(owner);
            var workspace = incoming[index];
            var old = VisibleWorkspaces.FirstOrDefault(item => item.Id == workspace.Id);
            var item = old is not null && ReferenceEquals(old.Workspace, workspace)
                ? old : new WorkspaceItemViewModel(workspace, workspace.Id == selectedId);
            var existingIndex = VisibleWorkspaces.IndexOf(item);
            if (existingIndex >= 0) { if (existingIndex != index) VisibleWorkspaces.Move(existingIndex, index); }
            else if (index < VisibleWorkspaces.Count) VisibleWorkspaces[index] = item;
            else VisibleWorkspaces.Add(item);
            item.IsCurrent = workspace.Id == selectedId;
        }
        while (VisibleWorkspaces.Count > incoming.Count) VisibleWorkspaces.RemoveAt(VisibleWorkspaces.Count - 1);
        VerifyOwner(owner);
        NotifyPagedCatalogState();
        _workspaceWindow.Publish(WorkspacePages.CollectionVersion, incoming.FirstOrDefault()?.Id);
        WorkspaceWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearObsoletePageState()
    {
        if (_pageOwner is null || _pageOwner == CaptureOwner()) return;
        _queryDelay?.Cancel();
        WorkspacePages.Clear();
        _pageOwner = null;
        _workspaceWindow.Reset();
        VisibleWorkspaces.Clear();
        NotifyPagedCatalogState();
    }

    private void NotifyPagedCatalogState()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(ArchivedCount));
        OnPropertyChanged(nameof(ActiveTabLabel));
        OnPropertyChanged(nameof(ArchivedTabLabel));
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(CanArchive));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(UsesPagedCatalog));
        OnPropertyChanged(nameof(WorkspaceResultSummary));
    }
}
