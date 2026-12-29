using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceLifecycleService
{
    Task<WorkspaceDeletionImpactDto> GetDeletionImpactAsync(int workspaceId, CancellationToken cancellationToken = default);
    Task DeletePermanentlyAsync(int workspaceId, CancellationToken cancellationToken = default);
    Task<int> PurgeExpiredTombstonesAsync(CancellationToken cancellationToken = default);
}
