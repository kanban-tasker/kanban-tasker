namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceAccessService
{
    Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default);

    Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default);
}
