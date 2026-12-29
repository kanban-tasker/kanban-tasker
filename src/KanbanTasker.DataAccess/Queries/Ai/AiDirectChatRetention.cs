using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Response data expires after 24 hours; resolved identity tombstones survive 30 days.</summary>
public static class AiDirectChatRetention
{
    public static async Task CleanupAsync(KanbanDbContext db, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 100);
        var responseIds = await ExpiredResponses(db).OrderBy(item => item.Id).Select(item => item.Id)
            .Take(batchSize).ToListAsync(cancellationToken);
        await ExpiredResponses(db).Where(item => responseIds.Contains(item.Id)).ExecuteUpdateAsync(setters =>
            setters.SetProperty(item => item.ProtectedResponse, string.Empty), cancellationToken);
        var receiptIds = await ExpiredReceipts(db).OrderBy(item => item.Id).Select(item => item.Id)
            .Take(batchSize).ToListAsync(cancellationToken);
        await ExpiredReceipts(db).Where(item => receiptIds.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    private static IQueryable<AiDirectChatOperationEntity> ExpiredResponses(KanbanDbContext db) => db.Database.IsSqlite()
        ? db.AiDirectChatOperations.FromSqlRaw("""
            SELECT * FROM "AiDirectChatOperations"
            WHERE "Status" = 'completed' AND "ProtectedResponse" <> '' AND julianday("ResponseExpiresAt") <= julianday('now')
            """)
        : db.AiDirectChatOperations.Where(item => item.Status == "completed" && item.ProtectedResponse != string.Empty
            && item.ResponseExpiresAt <= DateTimeOffset.UtcNow);

    private static IQueryable<AiDirectChatOperationEntity> ExpiredReceipts(KanbanDbContext db) => db.Database.IsSqlite()
        ? db.AiDirectChatOperations.FromSqlRaw("""
            SELECT * FROM "AiDirectChatOperations"
            WHERE "Status" IN ('completed', 'execution_unknown', 'rejected')
              AND julianday("CompletedAt") <= julianday('now', '-30 days')
              AND NOT EXISTS (SELECT 1 FROM "AiAccountingOperations" a WHERE a."DirectChatOperationId" = "AiDirectChatOperations"."Id"
                AND a."Status" NOT IN ('completed', 'released'))
            """)
        : db.AiDirectChatOperations.Where(item => (item.Status == "completed" || item.Status == "execution_unknown" || item.Status == "rejected")
            && item.CompletedAt <= DateTimeOffset.UtcNow.AddDays(-30)
            && !db.AiAccountingOperations.Any(accounting => accounting.DirectChatOperationId == item.Id
                && accounting.Status != "completed" && accounting.Status != "released"));
}
