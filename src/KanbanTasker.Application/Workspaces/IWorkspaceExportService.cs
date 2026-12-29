using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceExportService
{
    Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportCurrentUserWorkspacesAsync(CancellationToken cancellationToken = default);
}
