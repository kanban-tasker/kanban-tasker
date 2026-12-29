using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace KanbanTasker.DataAccess.Mcp;

public sealed record McpConnectedAppRow(string AuthorizationId, string ClientName, string[] Scopes,
    int[] WorkspaceIds, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt,
    DateTimeOffset AbsoluteExpiresAt, DateTimeOffset InactivityExpiresAt, DateTimeOffset? RevokedAt);

public sealed class McpConnectedAppStore(McpDbContext db, TimeProvider timeProvider)
{
    public Task<bool> IsAccountActiveAsync(int userProfileId, CancellationToken cancellationToken)
    {
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM public."UserProfiles"
                WHERE "Id" = {userProfileId} AND "DeletionRequestedAt" IS NULL) AS "Value"
            """).SingleAsync(cancellationToken);
    }

    public Task<McpConnectedAppRow[]> ReadPageAsync(int userProfileId, string after, CancellationToken cancellationToken)
    {
        return (from grant in db.Grants.AsNoTracking()
                join client in db.Set<OpenIddictEntityFrameworkCoreApplication>().AsNoTracking()
                    on grant.ClientId equals client.ClientId
                where grant.UserProfileId == userProfileId && string.Compare(grant.AuthorizationId, after) > 0
                orderby grant.AuthorizationId
                select new McpConnectedAppRow(grant.AuthorizationId, client.DisplayName ?? grant.ClientId,
                    grant.Scopes, grant.Workspaces.OrderBy(item => item.WorkspaceId).Select(item => item.WorkspaceId).ToArray(),
                    grant.CreatedAt, grant.LastUsedAt, grant.AbsoluteExpiresAt, grant.InactivityExpiresAt, grant.RevokedAt))
            .Take(26)
            .ToArrayAsync(cancellationToken);
    }

    public async Task<bool> DisconnectOwnedAsync(int userProfileId, string authorizationId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var owned = db.Grants.Where(grant => grant.UserProfileId == userProfileId && grant.AuthorizationId == authorizationId);

        // This owner-scoped authoritative deny is committed before framework cleanup.
        // Repeating it is safe; foreign and missing IDs share the same public outcome.
        var changed = await owned.Where(grant => grant.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(grant => grant.RevokedAt, now), cancellationToken);

        return changed != 0 || await owned.AnyAsync(cancellationToken);
    }
}
