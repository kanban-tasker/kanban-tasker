using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceProvisioningService
{
    Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default);

    Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> GetWorkspaceDetailsAsync(int workspaceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> CreateWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> UpdateWorkspaceAsync(int workspaceId, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken = default);

    Task ArchiveWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> RestoreWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default);
}
