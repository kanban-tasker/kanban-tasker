using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

internal static class RemoteWorkspaceGuard
{
    private const string WorkspaceLoadingMessage =
        "Your cloud workspace is still loading. Wait a moment and try again.";

    public static int RequireCurrentWorkspaceId(IWorkspaceContext workspaceContext)
    {
        if (workspaceContext.CurrentWorkspaceId is int workspaceId && workspaceId > 0)
        {
            return workspaceId;
        }

        throw new CloudSessionRefreshUnavailableException(WorkspaceLoadingMessage);
    }
}
