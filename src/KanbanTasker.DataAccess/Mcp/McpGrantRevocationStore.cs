using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>Persists a grant-wide deny independently of token creation/pruning races.</summary>
public sealed class McpGrantRevocationStore(McpDbContext db, TimeProvider timeProvider)
{
    public async Task RevokeAsync(string authorizationId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationId);
        var revokedAt = timeProvider.GetUtcNow();

        await db.Grants
            .Where(grant => grant.AuthorizationId == authorizationId && grant.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(grant => grant.RevokedAt, revokedAt), cancellationToken);
    }
}
