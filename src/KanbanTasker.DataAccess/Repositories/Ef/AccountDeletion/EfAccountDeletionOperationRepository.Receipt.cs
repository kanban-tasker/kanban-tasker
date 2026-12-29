using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAccountDeletionOperationRepository
{
    public async Task<bool> AcknowledgeReceiptAsync(long id, int accountId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        // Only this bounded transition makes the accepted work discoverable. Workers cannot
        // delete a profile before its client has persisted a recovery capability.
        var changed = db.Database.IsNpgsql()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Status" = 'pending', "UpdatedAt" = clock_timestamp(), "NextAttemptAt" = clock_timestamp()
                WHERE "Id" = {id} AND "UserProfileId" = {accountId} AND "WorkflowVersion" = 1
                  AND "Status" = 'awaiting_receipt' AND "PayloadExpiresAt" > clock_timestamp()
                """, cancellationToken)
            : db.Database.IsSqlite()
                ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "AccountDeletionOperations"
                    SET "Status" = 'pending', "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                        "NextAttemptAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                    WHERE "Id" = {id} AND "UserProfileId" = {accountId} AND "WorkflowVersion" = 1
                      AND "Status" = 'awaiting_receipt' AND julianday("PayloadExpiresAt") > julianday('now')
                    """, cancellationToken)
                : await db.AccountDeletionOperations.Where(operation => operation.Id == id
                        && operation.UserProfileId == accountId && operation.WorkflowVersion == 1
                        && operation.Status == "awaiting_receipt" && operation.PayloadExpiresAt > DateTimeOffset.UtcNow)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.Status, "pending")
                        .SetProperty(operation => operation.UpdatedAt, operation => DateTimeOffset.UtcNow)
                        .SetProperty(operation => operation.NextAttemptAt, operation => DateTimeOffset.UtcNow), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed == 1;
    }
}
