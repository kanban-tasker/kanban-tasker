namespace KanbanTasker.Shared.Services;

public interface ICloudSessionReconciliationService
{
    Task<WorkspaceCatalogState> ReconcileAsync(bool force = false);

    void ClearWorkspaceState();
}
