using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Minimizes resolved recovery state; never removes unresolved accounting evidence.</summary>
public static class AiAccountingRetention
{
    public const int MetadataRetentionDays = 30;

    public static void MinimizeResolved(AiAccountingOperationEntity operation)
    {
        if (operation.Status is not ("completed" or "released"))
            throw new InvalidOperationException("Only resolved AI accounting payloads may be removed.");

        operation.ReservationRequestJson = string.Empty;
        operation.ReservationJson = string.Empty;
        operation.CommitRequestJson = string.Empty;
        operation.RecoveryAttempts = 0;
        operation.PayloadsClearedAt = operation.UpdatedAt;
    }

    public static async Task<int> CleanupAsync(KanbanDbContext db, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 100);

        // Recheck eligibility in each mutation; another process may act after discovery.
        var expiredIds = await Expired(db).OrderBy(item => item.Id)
            .Select(item => item.Id).Take(batchSize).ToListAsync(cancellationToken);
        var deleted = await Expired(db).Where(item => expiredIds.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken);

        var payloadIds = await Resolved(db).Where(item => item.PayloadsClearedAt == null)
            .OrderBy(item => item.Id).Select(item => item.Id).Take(batchSize).ToListAsync(cancellationToken);
        await Resolved(db).Where(item => item.PayloadsClearedAt == null && payloadIds.Contains(item.Id)).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.ReservationRequestJson, string.Empty)
            .SetProperty(item => item.ReservationJson, string.Empty)
            .SetProperty(item => item.CommitRequestJson, string.Empty)
            .SetProperty(item => item.RecoveryAttempts, 0)
            .SetProperty(item => item.PayloadsClearedAt, item => item.CompletedAt), cancellationToken);

        return deleted;
    }

    private static IQueryable<AiAccountingOperationEntity> Resolved(KanbanDbContext db) =>
        db.AiAccountingOperations.Where(item => item.WorkflowVersion == AiAccountingOwnership.WorkflowVersion
            && (item.Status == "completed" || item.Status == "released")
            && item.CompletedAt != null && item.LockedUntil == null && item.AttemptToken == string.Empty);

    private static IQueryable<AiAccountingOperationEntity> Expired(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.AiAccountingOperations.FromSqlRaw("""
                SELECT * FROM "AiAccountingOperations"
                WHERE "WorkflowVersion" = 1 AND "Status" IN ('completed', 'released')
                    AND "LockedUntil" IS NULL AND "AttemptToken" = ''
                    AND julianday("CompletedAt") <= julianday('now', '-30 days')
                """)
            : Resolved(db).Where(item => item.CompletedAt <= DateTimeOffset.UtcNow.AddDays(-MetadataRetentionDays));
}
