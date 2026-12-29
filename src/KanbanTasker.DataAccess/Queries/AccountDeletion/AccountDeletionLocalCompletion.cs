using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Couples the product tombstone to the durable Billing-confirmation stage in the caller's transaction.</summary>
public static class AccountDeletionLocalCompletion
{
    public static async Task<bool> AdvanceAsync(
        KanbanDbContext db,
        long operationId,
        int accountId,
        string attemptToken,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Local deletion completion requires the deletion transaction.");

        AccountDeletionOwnership.ValidateToken(attemptToken);
        if (await db.UserProfiles.AnyAsync(profile => profile.Id == accountId, cancellationToken) ||
            !await db.DeletedUserProfiles.AnyAsync(profile => profile.UserProfileId == accountId, cancellationToken))
            return false;

        if (db.Database.IsNpgsql())
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Stage" = 'billing_confirmation_pending', "Status" = 'pending', "ProtectedPayload" = '',
                    "AttemptToken" = '', "LockedUntil" = NULL, "FailureCode" = '',
                    "NextAttemptAt" = clock_timestamp(), "UpdatedAt" = clock_timestamp()
                WHERE "Id" = {operationId} AND "UserProfileId" = {accountId} AND "WorkflowVersion" = 1
                  AND "Stage" = 'local_deletion_pending' AND "Status" = 'processing'
                  AND "AttemptToken" = {attemptToken} AND "LockedUntil" > clock_timestamp()
                  AND "PayloadExpiresAt" > clock_timestamp()
                """, cancellationToken) == 1;

        if (db.Database.IsSqlite())
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Stage" = 'billing_confirmation_pending', "Status" = 'pending', "ProtectedPayload" = '',
                    "AttemptToken" = '', "LockedUntil" = NULL, "FailureCode" = '',
                    "NextAttemptAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {operationId} AND "UserProfileId" = {accountId} AND "WorkflowVersion" = 1
                  AND "Stage" = 'local_deletion_pending' AND "Status" = 'processing'
                  AND "AttemptToken" = {attemptToken} AND julianday("LockedUntil") > julianday('now')
                  AND julianday("PayloadExpiresAt") > julianday('now')
                """, cancellationToken) == 1;

        return await AccountDeletionOwnership.Owned(db, operationId, attemptToken)
            .Where(operation => operation.UserProfileId == accountId && operation.Stage == "local_deletion_pending")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(operation => operation.Stage, "billing_confirmation_pending")
                .SetProperty(operation => operation.Status, "pending")
                .SetProperty(operation => operation.ProtectedPayload, string.Empty)
                .SetProperty(operation => operation.AttemptToken, string.Empty)
                .SetProperty(operation => operation.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(operation => operation.FailureCode, string.Empty)
                .SetProperty(operation => operation.NextAttemptAt, operation => DateTimeOffset.UtcNow)
                .SetProperty(operation => operation.UpdatedAt, operation => DateTimeOffset.UtcNow), cancellationToken) == 1;
    }
}
