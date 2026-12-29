using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Database-time ownership for deletion stages; never performs an external side effect.</summary>
public static class AccountDeletionOwnership
{
    public const int WorkflowVersion = 1;
    public const int LeaseSeconds = 120;

    public static IQueryable<AccountDeletionOperationEntity> Owned(KanbanDbContext db, long id, string token) =>
        db.Database.IsSqlite()
            ? db.AccountDeletionOperations.FromSqlInterpolated($"""
                SELECT * FROM "AccountDeletionOperations"
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {token} AND julianday("LockedUntil") > julianday('now')
                  AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
                """)
            : db.Database.IsNpgsql()
                ? db.AccountDeletionOperations.FromSqlInterpolated($"""
                    SELECT * FROM "AccountDeletionOperations"
                    WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                      AND "AttemptToken" = {token} AND "LockedUntil" > clock_timestamp()
                      AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                    """)
                : db.AccountDeletionOperations.Where(item => item.Id == id && item.WorkflowVersion == WorkflowVersion
                && item.Status == "processing" && item.AttemptToken == token && item.LockedUntil > DateTimeOffset.UtcNow
                && (item.Stage == "billing_confirmation_pending" || item.PayloadExpiresAt > DateTimeOffset.UtcNow));

    public static Task<int> LockAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Deletion transitions require a transaction.");
        if (db.Database.IsNpgsql())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations" SET "UpdatedAt" = clock_timestamp()
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {token} AND "LockedUntil" > clock_timestamp()
                  AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                """, cancellationToken);
        if (db.Database.IsSqlite())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations" SET "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {token} AND julianday("LockedUntil") > julianday('now')
                  AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
                """, cancellationToken);
        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.UpdatedAt,
            item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static void ValidateToken(string token)
    {
        if (!token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token.AsSpan(3), "N", out _))
            throw new ArgumentException("A fresh versioned deletion attempt token is required.", nameof(token));
    }
}
