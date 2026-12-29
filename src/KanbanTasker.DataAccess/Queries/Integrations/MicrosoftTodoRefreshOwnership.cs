using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public sealed record MicrosoftTodoRefreshClaim(int ConnectionId, Guid Generation, Guid Attempt, Guid ExpectedAttempt = default);

/// <summary>Database-time ownership for a bounded Microsoft token request; no transaction spans HTTP.</summary>
public static class MicrosoftTodoRefreshOwnership
{
    public static async Task<bool> TryClaimAsync(KanbanDbContext db, MicrosoftTodoRefreshClaim claim, CancellationToken cancellationToken)
    {
        if (claim.ConnectionId <= 0 || claim.Attempt == Guid.Empty)
        {
            throw new ArgumentException("Refresh ownership requires a connection and fresh attempt token.", nameof(claim));
        }

        return await db.MicrosoftTodoConnections
            .Where(row => row.Id == claim.ConnectionId && row.Generation == claim.Generation && row.RevokedAt == null &&
                          row.RefreshAttempt == claim.ExpectedAttempt &&
                          (row.RefreshLeaseExpiresAt == null || row.RefreshLeaseExpiresAt <= DateTime.UtcNow))
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.RefreshAttempt, claim.Attempt)
                .SetProperty(row => row.RefreshLeaseExpiresAt, DateTime.UtcNow.AddSeconds(120)), cancellationToken) == 1;
    }

    public static async Task<bool> CompleteAsync(
        KanbanDbContext db, MicrosoftTodoRefreshClaim claim, string protectedAccessToken, string protectedRefreshToken,
        DateTimeOffset expiresAt, DateTimeOffset refreshedAt, CancellationToken cancellationToken) =>
        await Owned(db, claim).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.ProtectedAccessToken, protectedAccessToken)
            .SetProperty(row => row.ProtectedRefreshToken, protectedRefreshToken)
            .SetProperty(row => row.AccessTokenExpiresAt, expiresAt)
            .SetProperty(row => row.LastRefreshAt, refreshedAt)
            .SetProperty(row => row.RefreshLeaseExpiresAt, (DateTime?)null), cancellationToken) == 1;

    public static async Task<bool> RevokeAsync(KanbanDbContext db, MicrosoftTodoRefreshClaim claim, CancellationToken cancellationToken)
    {
        var revokedSubject = $"revoked:{claim.ConnectionId}:{Guid.NewGuid():N}";
        var generation = Guid.NewGuid();
        return await Owned(db, claim).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.RevokedAt, DateTimeOffset.UtcNow)
            .SetProperty(row => row.ProtectedAccessToken, string.Empty)
            .SetProperty(row => row.ProtectedRefreshToken, string.Empty)
            .SetProperty(row => row.AccessTokenExpiresAt, DateTimeOffset.UnixEpoch)
            .SetProperty(row => row.Subject, revokedSubject)
            .SetProperty(row => row.Generation, generation)
            .SetProperty(row => row.RefreshAttempt, Guid.Empty)
            .SetProperty(row => row.RefreshLeaseExpiresAt, (DateTime?)null), cancellationToken) == 1;
    }

    public static Task<int> ReleaseAsync(KanbanDbContext db, MicrosoftTodoRefreshClaim claim, CancellationToken cancellationToken) =>
        Owned(db, claim).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.RefreshLeaseExpiresAt, (DateTime?)null), cancellationToken);

    private static IQueryable<MicrosoftTodoConnectionEntity> Owned(KanbanDbContext db, MicrosoftTodoRefreshClaim claim) =>
        db.MicrosoftTodoConnections.Where(row =>
            row.Id == claim.ConnectionId && row.Generation == claim.Generation && row.RefreshAttempt == claim.Attempt &&
            row.RevokedAt == null && row.RefreshLeaseExpiresAt > DateTime.UtcNow);
}
