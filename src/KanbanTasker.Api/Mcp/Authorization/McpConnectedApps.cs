using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpConnectedApps(McpConnectedAppStore store, McpAuthorizationRevocation revocation,
    McpWorkspaceMembershipReader membership, TimeProvider clock) : IConnectedAppStore
{
    public Task<bool> IsAccountActiveAsync(int userProfileId, CancellationToken cancellationToken)
        => store.IsAccountActiveAsync(userProfileId, cancellationToken);

    public async Task<ConnectedAppPage> ReadPageAsync(int userProfileId, string after, CancellationToken cancellationToken)
    {
        var rows = await store.ReadPageAsync(userProfileId, after, cancellationToken);
        var displayed = rows.Take(25).ToArray();
        var workspaceIds = displayed.SelectMany(row => row.WorkspaceIds).Distinct().ToArray();
        var choices = await membership.ReadConnectionPageNamesAsync(userProfileId, workspaceIds, cancellationToken);
        var names = choices.ToDictionary(choice => choice.Id, choice => choice.Name);
        var now = clock.GetUtcNow();
        var items = displayed.Select(row =>
        {
            var expiresAt = row.AbsoluteExpiresAt < row.InactivityExpiresAt ? row.AbsoluteExpiresAt : row.InactivityExpiresAt;
            var status = row.RevokedAt.HasValue ? "disconnected" : expiresAt <= now ? "expired" : "active";
            var workspaces = row.WorkspaceIds.Select(id => new ConnectedAppWorkspace(id, names.GetValueOrDefault(id))).ToArray();
            return new ConnectedApp(row.AuthorizationId, row.ClientName, row.Scopes, row.WorkspaceIds, row.CreatedAt,
                row.LastUsedAt, expiresAt, row.RevokedAt, workspaces, status);
        }).ToArray();

        return new ConnectedAppPage(items, rows.Length > items.Length ? items[^1].ConnectionId : null);
    }

    public async Task DisconnectAsync(int userProfileId, string connectionId, CancellationToken cancellationToken)
    {
        if (await store.DisconnectOwnedAsync(userProfileId, connectionId, cancellationToken))
        {
            await revocation.RevokeAsync(connectionId, cancellationToken);
        }
    }
}
