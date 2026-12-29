using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceBootstrapService
{
    Task<WorkspaceDto> EnsureDefaultWorkspaceAsync(CancellationToken cancellationToken = default);
}
