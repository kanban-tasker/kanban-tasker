using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientWorkspaceLookup
{
    Task<WorkspaceDto?> FindWorkspaceAsync(
        int workspaceId,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null);
}
