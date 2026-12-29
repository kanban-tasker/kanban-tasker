using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpWorkspaceMembership(McpWorkspaceMembershipReader reader) : IDelegatedWorkspaceMembership
{
    public async Task<DelegatedWorkspaceChoicePage> ReadPageAsync(int userProfileId, int afterWorkspaceId,
        CancellationToken cancellationToken)
    {
        var rows = await reader.ReadPageAsync(userProfileId, afterWorkspaceId, cancellationToken);
        var page = rows.Take(25).Select(row => new DelegatedWorkspaceChoice(row.Id, row.Name)).ToArray();
        return new DelegatedWorkspaceChoicePage(page, rows.Length > page.Length ? page[^1].Id : null);
    }

    public async Task<IReadOnlyList<DelegatedWorkspace>> ReadAccessibleActiveAsync(int userProfileId, IReadOnlyCollection<int> workspaceIds,
        CancellationToken cancellationToken)
    {
        var accessible = await reader.ReadAccessibleActiveAsync(userProfileId, workspaceIds.ToArray(), cancellationToken);
        return accessible.Select(row => new DelegatedWorkspace(row.Id, row.Name)).ToArray();
    }
}
