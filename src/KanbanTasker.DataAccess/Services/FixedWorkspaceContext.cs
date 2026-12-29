using KanbanTasker.Shared.Services;

namespace KanbanTasker.DataAccess.Services;

internal sealed class FixedWorkspaceContext(int workspaceId) : IWorkspaceContext
{
    public int? CurrentWorkspaceId => workspaceId;
}
