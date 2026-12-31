using System.Collections.ObjectModel;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class WorkspacesViewModel : Observable, IDisposable
{
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly List<WorkspaceDto> _allWorkspaces = [];
    private string _searchText = string.Empty;
    private bool _showArchived;
    private bool _isBusy;
    private string _statusText = string.Empty;
    private bool _showRetryAction;
    private readonly IBackendSessionService? _backendSession;
    private readonly IWorkspaceDataModeService? _dataMode;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private CatalogOwner? _operationOwner;
    private CatalogOwner? _displayOwner;
    private bool _disposed;
    private sealed record CatalogOwner(int? AccountId, long Generation, WorkspaceDataMode Mode);

    public WorkspacesViewModel(IWorkspaceSelectionService workspaceSelectionService,
        IBackendSessionService? backendSession = null, IWorkspaceDataModeService? dataMode = null)
    {
        _workspaceSelectionService = workspaceSelectionService;
        _backendSession = backendSession;
        _dataMode = dataMode;
        InitializePaging();
        _workspaceSelectionService.SelectedWorkspaceChanged += WorkspaceSelectionService_SelectedWorkspaceChanged;
        if (_backendSession is not null) _backendSession.SessionChanged += SessionChanged;
        if (_dataMode is not null) _dataMode.ModeChanged += ModeChanged;
    }

    public ObservableCollection<WorkspaceItemViewModel> VisibleWorkspaces { get; } = [];

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                if (UsesPagedCatalog) _ = UiTask.ObserveAsync(QueuePagedQueryAsync());
                else ApplyFilter();
            }
        }
    }

    public bool ShowArchived
    {
        get => _showArchived;
        set
        {
            if (SetProperty(ref _showArchived, value))
            {
                if (UsesPagedCatalog) _ = UiTask.ObserveAsync(QueuePagedQueryAsync());
                else ApplyFilter();
                OnPropertyChanged(nameof(ActiveTabSelected));
                OnPropertyChanged(nameof(ArchivedTabSelected));
            }
        }
    }

    public bool ActiveTabSelected => !ShowArchived;
    public bool ArchivedTabSelected => ShowArchived;
    public long ActiveCount => UsesPagedCatalog ? WorkspacePages.Counts?.ActiveCount ?? 0 : _allWorkspaces.Count(workspace => workspace.ArchivedAt is null);
    public long ArchivedCount => UsesPagedCatalog ? WorkspacePages.Counts?.ArchivedCount ?? 0 : _allWorkspaces.Count(workspace => workspace.ArchivedAt is not null);
    public string ActiveTabLabel => $"Active ({ActiveCount})";
    public string ArchivedTabLabel => $"Archived ({ArchivedCount})";
    public bool CanInteract => !IsBusy && !WorkspacePages.IsLoading;
    public bool CanArchive => ActiveCount > 1 && CanInteract;
    public bool IsEmpty => VisibleWorkspaces.Count == 0 && !WorkspacePages.IsLoading && !WorkspacePages.HasError;
    public string EmptyTitle => string.IsNullOrWhiteSpace(SearchText)
        ? ShowArchived ? "No archived workspaces" : "No active workspaces"
        : "No matching workspaces";
    public string EmptyMessage => string.IsNullOrWhiteSpace(SearchText)
        ? ShowArchived ? "Archived workspaces will appear here and can be restored." : "Create a workspace to start organizing your work."
        : "Try a different name or description.";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanInteract));
                OnPropertyChanged(nameof(CanArchive));
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public bool ShowRetryAction
    {
        get => _showRetryAction;
        private set => SetProperty(ref _showRetryAction, value);
    }

    public string? LastOperationErrorCode => _workspaceSelectionService.LastOperationErrorCode;

    public async Task InitializeAsync() => await ReloadAsync();

    public async Task ReloadAsync()
    {
        if (UsesPagedCatalog)
        {
            await ReloadPagedCatalogAsync();
            return;
        }
        await RunBusyAsync(async () =>
        {
            await _workspaceSelectionService.InitializeAsync();
            VerifyOwner(_operationOwner!);
            var result = await _workspaceSelectionService.LoadWorkspaceCatalogAsync(includeArchived: true);
            CommitCatalogResult(result, string.Empty);
        });
    }

    public async Task<bool> MakeCurrentAsync(WorkspaceItemViewModel item)
    {
        if (item.IsArchived)
        {
            return false;
        }

        var selected = false;
        await RunBusyAsync(async () =>
        {
            await _workspaceSelectionService.SelectWorkspaceAsync(item.Workspace);
            VerifyOwner(_operationOwner!);
            ReconcileCurrentWorkspace();
            SetStatus($"{item.Name} is now current.");
            selected = true;
        });
        return selected;
    }

    public async Task<WorkspaceDto?> CreateAsync(string name, string? description)
    {
        WorkspaceDto? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _workspaceSelectionService.CreateWorkspaceAsync(name, description);
            await RefreshAfterMutationAsync();
        });
        return result;
    }

    public async Task<WorkspaceDto?> UpdateAsync(int workspaceId, string name, string? description)
    {
        WorkspaceDto? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _workspaceSelectionService.UpdateWorkspaceAsync(workspaceId, name, description);
            await RefreshAfterMutationAsync();
        });
        return result;
    }

    public async Task<bool> ArchiveAsync(int workspaceId)
    {
        var result = false;
        await RunBusyAsync(async () =>
        {
            result = await _workspaceSelectionService.ArchiveWorkspaceAsync(workspaceId);
            await RefreshAfterMutationAsync();
        });
        return result;
    }

    public async Task<WorkspaceDto?> RestoreAsync(int workspaceId)
    {
        WorkspaceDto? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _workspaceSelectionService.RestoreWorkspaceAsync(workspaceId);
            await RefreshAfterMutationAsync();
        });
        return result;
    }

    public async Task<WorkspaceDeletionImpactDto?> GetDeletionImpactAsync(int workspaceId)
    {
        WorkspaceDeletionImpactDto? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _workspaceSelectionService.GetWorkspaceDeletionImpactAsync(workspaceId);
            if (result is null)
            {
                SetStatus(_workspaceSelectionService.StatusText, showRetryAction: false);
            }
        });
        return result;
    }

    public async Task<bool> DeletePermanentlyAsync(int workspaceId)
    {
        var deleted = false;
        await RunBusyAsync(async () =>
        {
            deleted = await _workspaceSelectionService.DeleteWorkspacePermanentlyAsync(workspaceId);
            await RefreshAfterMutationAsync();
        });
        return deleted;
    }

    private async Task RefreshAfterMutationAsync()
    {
        VerifyOwner(_operationOwner!);
        if (UsesPagedCatalog)
        {
            await ReloadPagedCatalogAsync();
            return;
        }
        var result = await _workspaceSelectionService.LoadWorkspaceCatalogAsync(includeArchived: true);
        CommitCatalogResult(result, _workspaceSelectionService.StatusText);
    }

    private void CommitCatalogResult(WorkspaceCatalogLoadResult result, string status)
    {
        var owner = _operationOwner!;
        void Commit()
        {
            VerifyOwner(owner);
            if (!result.IsAvailable)
            {
                _displayOwner = null;
                _allWorkspaces.Clear();
                ApplyFilter();
                SetStatus(result.Message, showRetryAction: true);
                return;
            }
            _displayOwner = owner;
            _allWorkspaces.Clear();
            _allWorkspaces.AddRange(result.Workspaces);
            ApplyFilter();
            VerifyOwner(owner);
            SetStatus(status);
        }
        if (owner.Mode == WorkspaceDataMode.Cloud && owner.AccountId is int id && _backendSession is not null)
            _backendSession.CommitAccountState(id, owner.Generation, Commit);
        else Commit();
    }

    private async Task RunBusyAsync(Func<Task> operation)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            _operationOwner = CaptureOwner();
            IsBusy = true;
            VerifyOwner(_operationOwner);
            await operation();
        }
        catch (OperationCanceledException) when (_operationOwner != CaptureOwner()) { ClearObsoleteDisplay(); }
        catch (Exception exception)
        {
            if (_operationOwner != CaptureOwner()) { ClearObsoleteDisplay(); return; }
            SetStatus(string.IsNullOrWhiteSpace(_workspaceSelectionService.StatusText)
                ? $"Workspace operation failed. {exception.Message}"
                : _workspaceSelectionService.StatusText,
                showRetryAction: true);
        }
        finally
        {
            _operationOwner = null;
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        if (UsesPagedCatalog)
        {
            PublishPagedRows();
            return;
        }
        var filterOwner = _displayOwner;
        if (filterOwner is not null && filterOwner != CaptureOwner()) { ClearObsoleteDisplay(); return; }
        var search = SearchText.Trim();
        var selectedWorkspaceId = _workspaceSelectionService.SelectedWorkspace?.Id;
        var matches = _allWorkspaces
            .Where(workspace => (workspace.ArchivedAt is not null) == ShowArchived)
            .Where(workspace => string.IsNullOrWhiteSpace(search) ||
                                workspace.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                                workspace.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(workspace => workspace.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(workspace => new WorkspaceItemViewModel(workspace, workspace.Id == selectedWorkspaceId))
            .ToList();

        VisibleWorkspaces.Clear();
        foreach (var workspace in matches)
        {
            if (filterOwner is not null && filterOwner != CaptureOwner()) { ClearObsoleteDisplay(); return; }
            VisibleWorkspaces.Add(workspace);
        }

        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(ArchivedCount));
        OnPropertyChanged(nameof(ActiveTabLabel));
        OnPropertyChanged(nameof(ArchivedTabLabel));
        OnPropertyChanged(nameof(CanArchive));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private void WorkspaceSelectionService_SelectedWorkspaceChanged(object? sender, EventArgs e) => ReconcileCurrentWorkspace();

    private void ReconcileCurrentWorkspace()
    {
        var selectedWorkspaceId = _workspaceSelectionService.SelectedWorkspace?.Id;
        foreach (var item in VisibleWorkspaces)
        {
            item.IsCurrent = item.Id == selectedWorkspaceId;
        }
    }

    private void SetStatus(string? statusText, bool showRetryAction = false)
    {
        StatusText = statusText ?? string.Empty;
        ShowRetryAction = HasStatus && showRetryAction;
    }

    private CatalogOwner CaptureOwner()
    {
        var mode = _dataMode?.CurrentMode ?? (_backendSession is null ? WorkspaceDataMode.Local : WorkspaceDataMode.Cloud);
        return mode == WorkspaceDataMode.Local ? new(null, 0, mode)
            : new(_backendSession?.GetRememberedUser()?.Id, _backendSession?.AuthenticationGeneration ?? 0, mode);
    }

    private void VerifyOwner(CatalogOwner owner)
    {
        if (_disposed || owner != CaptureOwner()) throw new OperationCanceledException("The workspace account changed.");
    }

    private void ClearObsoleteDisplay()
    {
        if (_disposed || _displayOwner is null || _displayOwner == CaptureOwner()) return;
        _displayOwner = null;
        _allWorkspaces.Clear();
        ApplyFilter();
        SetStatus(string.Empty);
    }

    private void QueueDisplayCheck()
    {
        if (_uiContext is not null && _uiContext != SynchronizationContext.Current)
            _uiContext.Post(_ => { ClearObsoletePageState(); ClearObsoleteDisplay(); }, null);
        else { ClearObsoletePageState(); ClearObsoleteDisplay(); }
    }

    private void SessionChanged(object? sender, BackendSessionChangedEventArgs e) => QueueDisplayCheck();
    private void ModeChanged(object? sender, EventArgs e) => QueueDisplayCheck();

    public void Dispose()
    {
        _disposed = true;
        _queryDelay?.Cancel();
        WorkspacePages.Dispose();
        _workspaceSelectionService.SelectedWorkspaceChanged -= WorkspaceSelectionService_SelectedWorkspaceChanged;
        if (_backendSession is not null) _backendSession.SessionChanged -= SessionChanged;
        if (_dataMode is not null) _dataMode.ModeChanged -= ModeChanged;
    }
}
