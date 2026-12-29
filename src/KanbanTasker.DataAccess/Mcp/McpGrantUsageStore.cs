using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>Renews inactivity only for an authority that is still active at the write boundary.</summary>
public sealed class McpGrantUsageStore(McpDbContext db)
{
    public async Task<bool> RenewAsync(
        string authorizationId,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken)
    {
        var inactivityExpiry = observedAt.AddDays(30);
        var updated = await db.Grants
            .Where(grant => grant.AuthorizationId == authorizationId && grant.RevokedAt == null &&
                            grant.AbsoluteExpiresAt > observedAt && grant.InactivityExpiresAt > observedAt)
            .ExecuteUpdateAsync(update => update
                .SetProperty(grant => grant.LastUsedAt, observedAt)
                .SetProperty(grant => grant.InactivityExpiresAt,
                    grant => grant.AbsoluteExpiresAt < inactivityExpiry ? grant.AbsoluteExpiresAt : inactivityExpiry),
                cancellationToken);

        return updated == 1;
    }
}
