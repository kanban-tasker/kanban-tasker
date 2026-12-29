using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services;

public interface IWorkspaceServices
{
    List<WorkspaceDto> GetWorkspaces();

    List<WorkspaceDto> GetWorkspaces(bool includeArchived);

    WorkspaceDto? GetWorkspace(int workspaceId);

    RowOpResult<WorkspaceDto> SaveWorkspace(WorkspaceDto workspace);

    RowOpResult ArchiveWorkspace(int workspaceId);

    RowOpResult<WorkspaceDto> RestoreWorkspace(int workspaceId);

    RowOpResult<WorkspaceDeletionImpactDto> GetWorkspaceDeletionImpact(int workspaceId);

    RowOpResult DeleteWorkspacePermanently(int workspaceId);
}
