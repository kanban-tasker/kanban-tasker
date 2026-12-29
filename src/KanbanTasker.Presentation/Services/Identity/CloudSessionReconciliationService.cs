using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public sealed class CloudSessionReconciliationService(
    IBackendSessionService backendSessionService,
    IWorkspaceSelectionService workspaceSelectionService,
    IWorkspaceDataModeService dataModeService) : ICloudSessionReconciliationService
{
    private readonly object _sync = new();
    private Task<WorkspaceCatalogState>? _inFlight;
    private ReconciliationOwner? _inFlightOwner;
    private long _stateGeneration;
    private sealed record ReconciliationOwner(int? AccountId, long AuthenticationGeneration, WorkspaceDataMode Mode, long StateGeneration);

    private ReconciliationOwner CaptureOwner() => new(backendSessionService.GetRememberedUser()?.Id,
        backendSessionService.AuthenticationGeneration, dataModeService.CurrentMode, Interlocked.Read(ref _stateGeneration));

    public async Task<WorkspaceCatalogState> ReconcileAsync(bool force = false)
    {
        Task<WorkspaceCatalogState>? current;
        lock (_sync)
        {
            current = _inFlightOwner == CaptureOwner() ? _inFlight : null;
        }

        if (force && current is not null)
        {
            await current;
            lock (_sync)
            {
                if (ReferenceEquals(_inFlight, current))
                {
                    _inFlight = null;
                }
            }
        }

        return await GetOrStartReconciliationAsync();
    }

    private Task<WorkspaceCatalogState> GetOrStartReconciliationAsync()
    {
        lock (_sync)
        {
            var owner = CaptureOwner();
            if (_inFlight is not null && _inFlightOwner == owner)
            {
                return _inFlight;
            }

            var completion = new TaskCompletionSource<WorkspaceCatalogState>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reconciliation = completion.Task;
            _inFlight = reconciliation;
            _inFlightOwner = owner;
            _ = ReconcileAndCompleteAsync(completion, owner);
            return reconciliation;
        }
    }

    public void ClearWorkspaceState()
    {
        Interlocked.Increment(ref _stateGeneration);
        workspaceSelectionService.ClearSessionState();
    }

    private async Task ReconcileAndCompleteAsync(TaskCompletionSource<WorkspaceCatalogState> completion, ReconciliationOwner owner)
    {
        try
        {
            var result = await ReconcileCoreAsync(owner);
            completion.TrySetResult(owner == CaptureOwner() ? result : WorkspaceCatalogState.Unavailable);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_inFlight, completion.Task))
                {
                    _inFlight = null;
                }
            }
        }
    }

    private async Task<WorkspaceCatalogState> ReconcileCoreAsync(ReconciliationOwner owner)
    {
        if (owner != CaptureOwner()) return WorkspaceCatalogState.Unavailable;
        if (owner.Mode != WorkspaceDataMode.Cloud)
        {
            return WorkspaceCatalogState.Available;
        }

        if (owner.AccountId is null)
        {
            // Session replacement owns clearing protected state. A signed-out
            // reconciliation must not clear a newly signed-in account's catalog.
            return WorkspaceCatalogState.SignInRequired;
        }

        await workspaceSelectionService.InitializeAsync(force: true);
        if (owner != CaptureOwner()) return WorkspaceCatalogState.Unavailable;
        if (workspaceSelectionService.IsSignInRequired)
        {
            return WorkspaceCatalogState.SignInRequired;
        }

        if (workspaceSelectionService.IsAccessEnded)
        {
            return WorkspaceCatalogState.AccessRequired;
        }

        if (workspaceSelectionService.IsEnvironmentAccessDenied)
        {
            return WorkspaceCatalogState.EnvironmentAccessDenied;
        }

        return workspaceSelectionService.IsLoaded && string.IsNullOrWhiteSpace(workspaceSelectionService.StatusText)
            ? WorkspaceCatalogState.Available
            : WorkspaceCatalogState.Unavailable;
    }
}
