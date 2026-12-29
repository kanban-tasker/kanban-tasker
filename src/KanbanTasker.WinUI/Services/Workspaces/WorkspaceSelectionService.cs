using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed class WorkspaceSelectionService : Observable, IWorkspaceSelectionService, IClientWorkspacePageReader, IClientWorkspaceLookup
{
    private readonly IWorkspaceSelectionDataSource _workspaceDataSource;
    private readonly IWorkspaceServices _workspaceServices;
    private readonly ISettingsService _settings;
    private readonly IWorkspaceDataModeService _dataModeService;
    private readonly LocalFileDeletionProcessor _localFileDeletionProcessor;
    private readonly IBackendSessionService? _backendSession;
    private long _catalogGeneration;
    private CatalogOwner? _loadedOwner;
    private sealed record CatalogOwner(long CatalogGeneration, WorkspaceDataMode Mode, int? AccountId, long? AuthenticationGeneration);
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private WorkspaceDto? _selectedWorkspace;
    private bool _isLoaded;
    private bool _catalogIsPartial;
    private bool _isBusy;
    private bool _isSignInRequired;
    private bool _isAccessEnded;
    private bool _isEnvironmentAccessDenied;
    private bool _suppressSelectedWorkspaceChanged;
    private string _statusText = string.Empty;

    public WorkspaceSelectionService(
        IWorkspaceSelectionDataSource workspaceDataSource,
        IWorkspaceServices workspaceServices,
        ISettingsService settings,
        IWorkspaceDataModeService dataModeService,
        LocalFileDeletionProcessor localFileDeletionProcessor,
        IBackendSessionService? backendSession = null)
    {
        _workspaceDataSource = workspaceDataSource;
        _workspaceServices = workspaceServices;
        _settings = settings;
        _dataModeService = dataModeService;
        _localFileDeletionProcessor = localFileDeletionProcessor;
        _backendSession = backendSession;
        _dataModeService.ModeChanged += (_, _) =>
        {
            ResetForDataModeChange();
        };
    }

    public event EventHandler? SelectedWorkspaceChanged;

    public ObservableCollection<WorkspaceDto> Workspaces { get; } = [];

    public int? CurrentWorkspaceId => SelectedWorkspace?.Id > 0 ? SelectedWorkspace.Id : null;

    public WorkspaceDto? SelectedWorkspace
    {
        get => _selectedWorkspace;
        private set
        {
            if (SetProperty(ref _selectedWorkspace, value))
            {
                OnPropertyChanged(nameof(CurrentWorkspaceId));
                if (!_suppressSelectedWorkspaceChanged)
                {
                    SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool IsLoaded
    {
        get => _isLoaded;
        private set => SetProperty(ref _isLoaded, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsSignInRequired
    {
        get => _isSignInRequired;
        private set => SetProperty(ref _isSignInRequired, value);
    }

    public bool IsAccessEnded
    {
        get => _isAccessEnded;
        private set => SetProperty(ref _isAccessEnded, value);
    }

    public bool IsEnvironmentAccessDenied
    {
        get => _isEnvironmentAccessDenied;
        private set => SetProperty(ref _isEnvironmentAccessDenied, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string? LastOperationErrorCode { get; private set; }

    public async Task InitializeAsync(bool force = false)
    {
        if (_loadedOwner is not null && !IsCatalogOwnerCurrent(_loadedOwner)) ClearSessionState();
        var owner = CaptureCatalogOwner();
        var source = _workspaceDataSource.Capture();
        await _loadLock.WaitAsync();
        try
        {
            VerifyCatalogOwner(owner);
            if (IsLoaded && !force)
            {
                ReadCachedCatalog(owner);
                return;
            }

            IsBusy = true;
            VerifyCatalogOwner(owner);
            var catalog = owner.Mode == WorkspaceDataMode.Cloud && source is IWorkspaceInitialPageReader initial
                ? await initial.LoadInitialWorkspacesAsync(account: CloudAccount(owner))
                : await source.LoadWorkspacesAsync(includeArchived: false, account: CloudAccount(owner));
            CommitCatalog(owner, () => ApplyCatalogState(catalog));
            if (!catalog.IsAvailable)
            {
                return;
            }

            var workspaces = catalog.Workspaces.ToList();
            var preferredId = _settings.Get(_dataModeService.GetSelectedWorkspaceSettingKey(), 0);
            if (owner.Mode == WorkspaceDataMode.Cloud && preferredId > 0
                && workspaces.All(workspace => workspace.Id != preferredId) && source is IClientWorkspaceLookup lookup)
            {
                var preferred = await lookup.FindWorkspaceAsync(preferredId, account: CloudAccount(owner));
                VerifyCatalogOwner(owner);
                if (preferred is not null) workspaces.Add(preferred);
            }
            if (workspaces.Count == 0 && owner.Mode == WorkspaceDataMode.Local)
            {
                VerifyCatalogOwner(owner);
                var created = await source.SaveWorkspaceAsync(new WorkspaceDto
                {
                    Name = "My Workspace"
                });
                VerifyCatalogOwner(owner);
                if (created is not null)
                {
                    workspaces = [created];
                }
            }
            else if (workspaces.Count == 0 && _dataModeService.IsCloudMode)
            {
                CommitCatalog(owner, () => StatusText = "No cloud workspace exists yet. Move this device's local workspace to cloud from your account settings.");
            }

            CommitCatalog(owner, () =>
            {
                ReplaceWorkspaces(workspaces, owner);
                var selected = Workspaces.FirstOrDefault(workspace => workspace.Id == preferredId)
                    ?? Workspaces.FirstOrDefault();
                var previousSelectedWorkspaceId = SelectedWorkspace?.Id;
                VerifyCatalogOwner(owner);
                SelectWorkspaceCore(selected, persist: false);
                if (force && previousSelectedWorkspaceId == SelectedWorkspace?.Id)
                    SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
                VerifyCatalogOwner(owner);
                _loadedOwner = owner;
                _catalogIsPartial = owner.Mode == WorkspaceDataMode.Cloud && source is IClientWorkspacePageReader;
                IsLoaded = true;
            });
        }
        catch (OperationCanceledException) when (!IsCatalogOwnerCurrent(owner)) { ClearInvalidLoadedCatalog(); }
        catch (Exception ex)
        {
            if (!IsCatalogOwnerCurrent(owner)) return;
            CommitCatalog(owner, () =>
            {
                ApplyCatalogState(WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable,
                    $"Workspaces could not be loaded. {ex.Message}"));
            });
        }
        finally
        {
            IsBusy = false;
            _loadLock.Release();
        }
    }

    private void ResetForDataModeChange()
    {
        ClearSessionState();
    }

    public async Task SelectWorkspaceAsync(WorkspaceDto? workspace)
    {
        var owner = CaptureCatalogOwner();
        try
        {
            await InitializeAsync();
            var selected = workspace is null ? null : await FindWorkspaceAsync(workspace.Id, account: CloudAccount(owner));
            CommitCatalog(owner, () =>
            {
                CacheWorkspace(selected, owner);
                SelectWorkspaceCore(selected, persist: true);
            });
        }
        catch (OperationCanceledException) when (!IsCatalogOwnerCurrent(owner)) { ClearInvalidLoadedCatalog(); }
    }

    public async Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived)
    {
        var result = await LoadWorkspaceCatalogAsync(includeArchived);
        return result.IsAvailable ? result.Workspaces : [];
    }

    public async Task<WorkspaceCatalogLoadResult> LoadWorkspaceCatalogAsync(
        bool includeArchived,
        CancellationToken cancellationToken = default)
    {
        if (_loadedOwner is not null && !IsCatalogOwnerCurrent(_loadedOwner)) ClearSessionState();
        var owner = CaptureCatalogOwner();
        if (!includeArchived && IsLoaded && !_catalogIsPartial)
        {
            return ReadCachedCatalog(owner);
        }

        var source = _workspaceDataSource.Capture();
        VerifyCatalogOwner(owner);
        var result = await source.LoadWorkspacesAsync(includeArchived, cancellationToken, CloudAccount(owner));
        CommitCatalog(owner, () => ApplyCatalogState(result));
        return result;
    }

    public async Task<WorkspaceDto?> FindWorkspaceAsync(
        int workspaceId, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null)
    {
        var owner = CaptureCatalogOwner();
        VerifyCatalogOwner(owner);
        if (account is not null && account != CloudAccount(owner))
            throw new ClientBillingAccountChangedException("The cloud account changed during workspace lookup.");
        var source = _workspaceDataSource.Capture();
        WorkspaceDto? workspace;
        if (owner.Mode == WorkspaceDataMode.Cloud && source is IClientWorkspaceLookup lookup)
            workspace = await lookup.FindWorkspaceAsync(workspaceId, cancellationToken, CloudAccount(owner));
        else
            workspace = Workspaces.FirstOrDefault(item => item.Id == workspaceId);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyCatalogOwner(owner);
        return workspace;
    }

    private void CacheWorkspace(WorkspaceDto? workspace, CatalogOwner owner)
    {
        if (workspace is null) return;
        VerifyCatalogOwner(owner);
        var existing = Workspaces.FirstOrDefault(item => item.Id == workspace.Id);
        if (existing is null) Workspaces.Add(workspace);
        else Workspaces[Workspaces.IndexOf(existing)] = workspace;
        VerifyCatalogOwner(owner);
    }

    public async Task<PageDto<WorkspaceDto>> ReadPageAsync(
        PageRequest page, DiscoveryPageFilters filters, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null)
    {
        var owner = CaptureCatalogOwner();
        VerifyCatalogOwner(owner);
        if (owner.Mode != WorkspaceDataMode.Cloud || account != CloudAccount(owner))
            throw new OperationCanceledException("The workspace catalog account changed.");
        if (_workspaceDataSource.Capture() is not IClientWorkspacePageReader reader)
            throw new InvalidOperationException("The cloud workspace source does not support incremental reads.");
        var result = await reader.ReadPageAsync(page, filters, cancellationToken, account, anchorWorkspaceId, beforeWorkspaceId);
        VerifyCatalogOwner(owner);
        return result;
    }

    public void ClearSessionState()
    {
        Interlocked.Increment(ref _catalogGeneration);
        _suppressSelectedWorkspaceChanged = true;
        try
        {
            IsLoaded = false;
            _catalogIsPartial = false;
            _loadedOwner = null;
            IsSignInRequired = false;
            IsAccessEnded = false;
            IsEnvironmentAccessDenied = false;
            StatusText = string.Empty;
            Workspaces.Clear();
            SelectedWorkspace = null;
        }
        finally
        {
            _suppressSelectedWorkspaceChanged = false;
        }

        SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description)
    {
        var owner = CaptureCatalogOwner();
        LastOperationErrorCode = null;
        var normalized = NormalizeName(name);
        var normalizedDescription = NormalizeDescription(description);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            StatusText = "Workspace name is required.";
            return null;
        }

        try
        {
            IsBusy = true;
            var result = await RunOwnedOperationAsync(owner, services => services.SaveWorkspace(new WorkspaceDto
            {
                Name = normalized,
                Description = normalizedDescription
            }));
            if (!result.Success || result.Entity is null)
            {
                LastOperationErrorCode = result.ErrorCode;
                StatusText = result.ErrorMessage ?? "Workspace could not be created.";
                return null;
            }

            await InitializeAsync(force: true);
            CommitCatalog(owner, () =>
            {
                CacheWorkspace(result.Entity, owner);
                SelectWorkspaceCore(result.Entity, persist: true);
            });
            return SelectedWorkspace;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description)
        => SelectedWorkspace is null
            ? null
            : await UpdateWorkspaceAsync(SelectedWorkspace.Id, name, description);

    public async Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description)
    {
        var owner = CaptureCatalogOwner();
        var selected = await FindWorkspaceAsync(workspaceId, account: CloudAccount(owner));
        var normalized = NormalizeName(name);
        var normalizedDescription = NormalizeDescription(description);
        if (selected is null || string.IsNullOrWhiteSpace(normalized))
        {
            StatusText = selected is null ? "Select a workspace first." : "Workspace name is required.";
            return null;
        }

        try
        {
            IsBusy = true;
            var wasCurrent = SelectedWorkspace?.Id == selected.Id;
            var result = await RunOwnedOperationAsync(owner, services => services.SaveWorkspace(new WorkspaceDto
            {
                Id = selected.Id,
                Name = normalized,
                Description = normalizedDescription,
                Slug = selected.Slug,
                Role = selected.Role,
                CreatedAt = selected.CreatedAt,
                ArchivedAt = selected.ArchivedAt,
                BoardCount = selected.BoardCount,
                ListCount = selected.ListCount
            }));
            if (!result.Success || result.Entity is null)
            {
                StatusText = result.ErrorMessage ?? "Workspace could not be renamed.";
                return null;
            }

            await InitializeAsync(force: true);
            VerifyCatalogOwner(owner);
            var updated = result.Entity;
            CommitCatalog(owner, () => CacheWorkspace(updated, owner));
            if (wasCurrent)
            {
                CommitCatalog(owner, () => SelectWorkspaceCore(updated, persist: true));
            }

            return updated;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ArchiveSelectedWorkspaceAsync()
        => SelectedWorkspace is not null && await ArchiveWorkspaceAsync(SelectedWorkspace.Id);

    public async Task<bool> ArchiveWorkspaceAsync(int workspaceId)
    {
        var owner = CaptureCatalogOwner();
        var selected = await FindWorkspaceAsync(workspaceId, account: CloudAccount(owner));
        if (selected is null)
        {
            StatusText = "Select a workspace first.";
            return false;
        }

        try
        {
            IsBusy = true;
            var result = await RunOwnedOperationAsync(owner, services => services.ArchiveWorkspace(selected.Id));
            if (!result.Success)
            {
                StatusText = result.ErrorMessage ?? "Workspace could not be archived.";
                return false;
            }

            await InitializeAsync(force: true);
            VerifyCatalogOwner(owner);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId)
    {
        var owner = CaptureCatalogOwner();
        try
        {
            IsBusy = true;
            LastOperationErrorCode = null;
            var result = await RunOwnedOperationAsync(owner, services => services.RestoreWorkspace(workspaceId));
            if (!result.Success || result.Entity is null)
            {
                LastOperationErrorCode = result.ErrorCode;
                StatusText = result.ErrorMessage ?? "Workspace could not be restored.";
                return null;
            }

            await InitializeAsync(force: true);
            CommitCatalog(owner, () => StatusText = $"{result.Entity.Name} was restored.");
            return result.Entity;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<WorkspaceDeletionImpactDto?> GetWorkspaceDeletionImpactAsync(int workspaceId)
    {
        var owner = CaptureCatalogOwner();
        LastOperationErrorCode = null;
        var result = await RunOwnedOperationAsync(owner, services => services.GetWorkspaceDeletionImpact(workspaceId));
        if (!result.Success || result.Entity is null)
        {
            LastOperationErrorCode = result.ErrorCode;
            StatusText = result.ErrorMessage ?? "Workspace deletion details could not be loaded.";
            return null;
        }

        return result.Entity;
    }

    public async Task<bool> DeleteWorkspacePermanentlyAsync(int workspaceId)
    {
        var owner = CaptureCatalogOwner();
        LastOperationErrorCode = null;
        try
        {
            IsBusy = true;
            var result = await RunOwnedOperationAsync(owner, services => services.DeleteWorkspacePermanently(workspaceId));
            if (!result.Success)
            {
                LastOperationErrorCode = result.ErrorCode;
                StatusText = result.ErrorMessage ?? "Workspace could not be deleted permanently.";
                return false;
            }

            await InitializeAsync(force: true);
            VerifyCatalogOwner(owner);
            if (owner.Mode == WorkspaceDataMode.Local)
            {
                await _localFileDeletionProcessor.ProcessAsync();
            }
            CommitCatalog(owner, () => StatusText = "Workspace deleted permanently.");
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SelectWorkspaceCore(WorkspaceDto? workspace, bool persist)
    {
        if (workspace is null)
        {
            SelectedWorkspace = null;
            return;
        }

        if (_selectedWorkspace?.Id == workspace.Id)
        {
            _selectedWorkspace = workspace;
            OnPropertyChanged(nameof(SelectedWorkspace));
            OnPropertyChanged(nameof(CurrentWorkspaceId));
            if (persist)
            {
                _settings.Set(_dataModeService.GetSelectedWorkspaceSettingKey(), workspace.Id);
            }

            return;
        }

        SelectedWorkspace = workspace;
        if (persist)
        {
            _settings.Set(_dataModeService.GetSelectedWorkspaceSettingKey(), workspace.Id);
        }
    }

    private void ReplaceWorkspaces(IReadOnlyCollection<WorkspaceDto> workspaces, CatalogOwner owner)
    {
        Workspaces.Clear();
        foreach (var workspace in workspaces.OrderBy(workspace => workspace.Name))
        {
            VerifyCatalogOwner(owner);
            Workspaces.Add(workspace);
        }
        VerifyCatalogOwner(owner);
    }

    private static string NormalizeName(string? name)
    {
        var normalized = name?.Trim() ?? string.Empty;
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private async Task<T> RunOwnedOperationAsync<T>(CatalogOwner owner, Func<IWorkspaceServices, T> operation)
    {
        VerifyCatalogOwner(owner);
        var services = _workspaceServices is IWorkspaceOperationSource source
            ? await source.CaptureOperationsAsync() : _workspaceServices;
        VerifyCatalogOwner(owner);
        var result = await Task.Run(() =>
        {
            // Do not clear observable UI collections from this worker thread.
            if (!IsCatalogOwnerCurrent(owner)) throw new OperationCanceledException("The workspace account changed before dispatch.");
            return operation(services);
        });
        VerifyCatalogOwner(owner);
        return result;
    }

    private static string NormalizeDescription(string? description)
    {
        var normalized = description?.Trim() ?? string.Empty;
        return normalized.Length > 500 ? normalized[..500] : normalized;
    }

    private void ApplyCatalogState(WorkspaceCatalogLoadResult result)
    {
        var selectionInvalidated = !result.IsAvailable && SelectedWorkspace is not null;
        if (!result.IsAvailable)
        {
            _suppressSelectedWorkspaceChanged = true;
            try
            {
                IsLoaded = false;
                _loadedOwner = null;
                Workspaces.Clear();
                SelectedWorkspace = null;
            }
            finally { _suppressSelectedWorkspaceChanged = false; }
        }
        IsSignInRequired = result.State == WorkspaceCatalogState.SignInRequired;
        IsAccessEnded = result.State == WorkspaceCatalogState.AccessRequired;
        IsEnvironmentAccessDenied = result.State == WorkspaceCatalogState.EnvironmentAccessDenied;
        StatusText = result.Message;
        // Subscribers reload their data when selection changes. Repeating this event for an
        // already-empty failed catalog would recursively retry the same unavailable service.
        if (selectionInvalidated) SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private ClientBillingAccountContext? CloudAccount(CatalogOwner owner) =>
        owner.Mode == WorkspaceDataMode.Cloud && _backendSession is not null
            ? new(owner.AccountId, owner.AuthenticationGeneration!.Value) : null;

    private CatalogOwner CaptureCatalogOwner()
    {
        var generation = _backendSession?.AuthenticationGeneration;
        return new(Interlocked.Read(ref _catalogGeneration), _dataModeService.CurrentMode,
            _backendSession?.GetRememberedUser()?.Id, generation);
    }

    private bool IsCatalogOwnerCurrent(CatalogOwner owner) =>
        owner.CatalogGeneration == Interlocked.Read(ref _catalogGeneration)
        && owner.Mode == _dataModeService.CurrentMode
        && (owner.Mode != WorkspaceDataMode.Cloud || owner.AccountId == _backendSession?.GetRememberedUser()?.Id
            && owner.AuthenticationGeneration == _backendSession?.AuthenticationGeneration);

    private void VerifyCatalogOwner(CatalogOwner owner)
    {
        if (!IsCatalogOwnerCurrent(owner))
        {
            ClearInvalidLoadedCatalog();
            throw new OperationCanceledException("The workspace account or data mode changed while loading.");
        }
    }

    private void ClearInvalidLoadedCatalog()
    {
        // An old continuation may invalidate only an obsolete snapshot, never a
        // catalog that another load has already committed for the current owner.
        if (_loadedOwner is { } loaded && !IsCatalogOwnerCurrent(loaded)) ClearSessionState();
    }

    private void CommitCatalog(CatalogOwner owner, Action action)
    {
        void Commit() { VerifyCatalogOwner(owner); action(); }
        try
        {
            if (owner.Mode == WorkspaceDataMode.Cloud && owner.AccountId is int id && _backendSession is not null)
                _backendSession.CommitAccountState(id, owner.AuthenticationGeneration!.Value, Commit);
            else Commit();
        }
        catch (OperationCanceledException) when (!IsCatalogOwnerCurrent(owner))
        {
            ClearInvalidLoadedCatalog();
            throw;
        }
    }

    private WorkspaceCatalogLoadResult ReadCachedCatalog(CatalogOwner owner)
    {
        WorkspaceCatalogLoadResult? result = null;
        CommitCatalog(owner, () =>
        {
            // A session can change between the initial cache check and owner capture.
            // The new owner must not adopt a catalog loaded by the previous one.
            if (_loadedOwner != owner)
            {
                ClearSessionState();
                throw new OperationCanceledException("The cached workspace account changed while loading.");
            }
            result = WorkspaceCatalogLoadResult.Available(Workspaces.ToList());
        });
        return result!;
    }

}
