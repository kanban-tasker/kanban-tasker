using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

/// <summary>Enforces each accepted payload's stored expiry without selecting a retention policy.</summary>
public sealed class EfAccountDeletionPayloadCleanup(IDbContextFactory<KanbanDbContext> factory) : IAccountDeletionPayloadCleanup
{
    public async Task<int> ClearExpiredAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var ids = await Expired(db).OrderBy(operation => operation.Id).Select(operation => operation.Id)
            .Take(limit).ToArrayAsync(cancellationToken);
        var changed = 0;
        foreach (var id in ids) changed += await ClearAsync(db, id, cancellationToken);
        return changed;
    }

    private static IQueryable<AccountDeletionOperationEntity> Expired(KanbanDbContext db)
    {
        if (db.Database.IsNpgsql())
            return db.AccountDeletionOperations.FromSqlRaw("""
                SELECT * FROM "AccountDeletionOperations"
                WHERE "WorkflowVersion" = 1 AND "ProtectedPayload" <> '' AND "PayloadExpiresAt" <= clock_timestamp()
                """);
        if (db.Database.IsSqlite())
            return db.AccountDeletionOperations.FromSqlRaw("""
                SELECT * FROM "AccountDeletionOperations"
                WHERE "WorkflowVersion" = 1 AND "ProtectedPayload" <> '' AND julianday("PayloadExpiresAt") <= julianday('now')
                """);
        return db.AccountDeletionOperations.Where(operation => operation.WorkflowVersion == 1
            && operation.ProtectedPayload != string.Empty && operation.PayloadExpiresAt <= DateTimeOffset.UtcNow);
    }

    private static Task<int> ClearAsync(KanbanDbContext db, long id, CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "ProtectedPayload" = '', "AttemptToken" = '', "LockedUntil" = NULL,
                    "Status" = CASE WHEN "Stage" IN ('billing_confirmation_pending', 'completed') THEN "Status" ELSE 'attention' END,
                    "FailureCode" = CASE WHEN "Stage" IN ('billing_confirmation_pending', 'completed') THEN "FailureCode" ELSE 'account_deletion_reconciliation_required' END,
                    "UpdatedAt" = clock_timestamp()
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "ProtectedPayload" <> ''
                  AND "PayloadExpiresAt" <= clock_timestamp()
                """, cancellationToken);
        if (db.Database.IsSqlite())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "ProtectedPayload" = '', "AttemptToken" = '', "LockedUntil" = NULL,
                    "Status" = CASE WHEN "Stage" IN ('billing_confirmation_pending', 'completed') THEN "Status" ELSE 'attention' END,
                    "FailureCode" = CASE WHEN "Stage" IN ('billing_confirmation_pending', 'completed') THEN "FailureCode" ELSE 'account_deletion_reconciliation_required' END,
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "ProtectedPayload" <> ''
                  AND julianday("PayloadExpiresAt") <= julianday('now')
                """, cancellationToken);
        return Expired(db).Where(operation => operation.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(operation => operation.ProtectedPayload, string.Empty)
            .SetProperty(operation => operation.AttemptToken, string.Empty)
            .SetProperty(operation => operation.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(operation => operation.Status, operation => operation.Stage == "billing_confirmation_pending" || operation.Stage == "completed"
                ? operation.Status : "attention")
            .SetProperty(operation => operation.FailureCode, operation => operation.Stage == "billing_confirmation_pending" || operation.Stage == "completed"
                ? operation.FailureCode : "account_deletion_reconciliation_required")
            .SetProperty(operation => operation.UpdatedAt, operation => DateTimeOffset.UtcNow), cancellationToken);
    }
}
