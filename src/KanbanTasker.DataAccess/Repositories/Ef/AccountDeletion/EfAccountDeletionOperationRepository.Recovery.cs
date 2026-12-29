using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAccountDeletionOperationRepository
{
    public Task<bool> BindBillingOperationAsync(long id, string attemptToken, string billingOperationId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(billingOperationId) || billingOperationId.Length > 64
            || !char.IsAsciiLetterOrDigit(billingOperationId[0])
            || billingOperationId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or ':' or '-')))
            throw new ArgumentException("Invalid Billing deletion operation identity.", nameof(billingOperationId));

        return ChangeOwnedAsync(id, attemptToken, (operation, _) =>
        {
            if (operation.Stage != "billing_pending"
                || operation.BillingOperationId.Length != 0 && operation.BillingOperationId != billingOperationId)
                return false;
            operation.BillingOperationId = billingOperationId;
            return true;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<long>> FindDueAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await Eligible(db).OrderBy(item => item.Id).Select(item => item.Id).Take(limit).ToListAsync(cancellationToken);
    }

    public async Task<AccountDeletionOperationEntity?> TryClaimAsync(long id, CancellationToken cancellationToken)
    {
        var token = "v1:" + Guid.NewGuid().ToString("N");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var changed = db.Database.IsNpgsql()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Status" = 'processing', "AttemptToken" = {token}, "AttemptCount" = "AttemptCount" + 1,
                    "LockedUntil" = clock_timestamp() + INTERVAL '120 seconds', "UpdatedAt" = clock_timestamp()
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" IN ('pending', 'processing')
                  AND ("LockedUntil" IS NULL OR "LockedUntil" <= clock_timestamp())
                  AND "NextAttemptAt" <= clock_timestamp()
                  AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                """, cancellationToken)
            : db.Database.IsSqlite()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Status" = 'processing', "AttemptToken" = {token}, "AttemptCount" = "AttemptCount" + 1,
                    "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds'),
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" IN ('pending', 'processing')
                  AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
                  AND julianday("NextAttemptAt") <= julianday('now')
                  AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
                """, cancellationToken)
            : await Eligible(db).Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, "processing").SetProperty(item => item.AttemptToken, token)
                .SetProperty(item => item.AttemptCount, item => item.AttemptCount + 1)
                .SetProperty(item => item.LockedUntil, item => DateTimeOffset.UtcNow.AddSeconds(AccountDeletionOwnership.LeaseSeconds))
                .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
        return changed == 1
            ? await AccountDeletionOwnership.Owned(db, id, token).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            : null;
    }

    public async Task<bool> RenewAsync(long id, string attemptToken, CancellationToken cancellationToken)
    {
        AccountDeletionOwnership.ValidateToken(attemptToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (db.Database.IsNpgsql())
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "LockedUntil" = clock_timestamp() + INTERVAL '120 seconds'
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {attemptToken} AND "LockedUntil" > clock_timestamp()
                  AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                """, cancellationToken) == 1;
        if (db.Database.IsSqlite())
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {attemptToken} AND julianday("LockedUntil") > julianday('now')
                  AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
                """, cancellationToken) == 1;
        return await AccountDeletionOwnership.Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.LockedUntil, item => DateTimeOffset.UtcNow.AddSeconds(AccountDeletionOwnership.LeaseSeconds)), cancellationToken) == 1;
    }

    public Task<bool> AdvanceAsync(long id, string attemptToken, AccountDeletionStage expectedStage,
        AccountDeletionStage nextStage, string? protectedPayload, CancellationToken cancellationToken)
    {
        AccountDeletionStages.ValidateAdvance(expectedStage, nextStage);
        if (protectedPayload is { Length: 0 or > 128_000 }) throw new ArgumentException("Deletion payload is empty or exceeds its bound.", nameof(protectedPayload));
        return ChangeOwnedAsync(id, attemptToken, (operation, now) =>
        {
            if (operation.Stage != AccountDeletionStages.Name(expectedStage)) return false;
            operation.Stage = AccountDeletionStages.Name(nextStage);
            if (protectedPayload is not null) operation.ProtectedPayload = protectedPayload;
            if (nextStage == AccountDeletionStage.Completed)
            {
                operation.ProtectedPayload = string.Empty;
                operation.Status = "completed";
                operation.CompletedAt = now;
                operation.LockedUntil = null;
                operation.AttemptToken = string.Empty;
            }
            operation.FailureCode = string.Empty;
            return true;
        }, cancellationToken);
    }

    public Task<bool> DeferAsync(long id, string attemptToken, TimeSpan delay, string failureCode, CancellationToken cancellationToken)
    {
        if (delay < TimeSpan.Zero || delay > TimeSpan.FromHours(24)) throw new ArgumentOutOfRangeException(nameof(delay));
        ValidateFailureCode(failureCode);
        return ChangeOwnedAsync(id, attemptToken, (operation, now) =>
        {
            operation.Status = "pending";
            operation.NextAttemptAt = now.Add(delay);
            operation.FailureCode = failureCode;
            operation.AttemptToken = string.Empty;
            operation.LockedUntil = null;
            return true;
        }, cancellationToken);
    }

    public Task<bool> RequireAttentionAsync(long id, string attemptToken, string failureCode, CancellationToken cancellationToken)
    {
        ValidateFailureCode(failureCode);
        return ChangeOwnedAsync(id, attemptToken, (operation, now) =>
        {
            operation.Status = "attention";
            operation.FailureCode = failureCode;
            operation.AttemptToken = string.Empty;
            operation.LockedUntil = null;
            return true;
        }, cancellationToken);
    }

    private async Task<bool> ChangeOwnedAsync(long id, string token,
        Func<AccountDeletionOperationEntity, DateTimeOffset, bool> change, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await AccountDeletionOwnership.LockAsync(db, id, token, cancellationToken) != 1) return false;
        var operation = await db.AccountDeletionOperations.SingleAsync(item => item.Id == id, cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (!change(operation, now)) return false;
        // The mutation predicate itself checks database time, including transitions that clear ownership.
        if (await PersistOwnedAsync(db, id, token, operation, cancellationToken) != 1) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static Task<int> PersistOwnedAsync(KanbanDbContext db, long id, string token,
        AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Stage" = {operation.Stage}, "Status" = {operation.Status}, "ProtectedPayload" = {operation.ProtectedPayload},
                    "BillingOperationId" = {operation.BillingOperationId},
                    "FailureCode" = {operation.FailureCode}, "NextAttemptAt" = {operation.NextAttemptAt},
                    "AttemptToken" = {operation.AttemptToken}, "LockedUntil" = {operation.LockedUntil},
                    "CompletedAt" = {operation.CompletedAt}, "UpdatedAt" = clock_timestamp()
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {token} AND "LockedUntil" > clock_timestamp()
                  AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                """, cancellationToken);
        if (db.Database.IsSqlite())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AccountDeletionOperations"
                SET "Stage" = {operation.Stage}, "Status" = {operation.Status}, "ProtectedPayload" = {operation.ProtectedPayload},
                    "BillingOperationId" = {operation.BillingOperationId},
                    "FailureCode" = {operation.FailureCode}, "NextAttemptAt" = {operation.NextAttemptAt},
                    "AttemptToken" = {operation.AttemptToken}, "LockedUntil" = {operation.LockedUntil},
                    "CompletedAt" = {operation.CompletedAt}, "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing'
                  AND "AttemptToken" = {token} AND julianday("LockedUntil") > julianday('now')
                  AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
                """, cancellationToken);
        return AccountDeletionOwnership.Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Stage, operation.Stage).SetProperty(item => item.Status, operation.Status)
            .SetProperty(item => item.BillingOperationId, operation.BillingOperationId)
            .SetProperty(item => item.ProtectedPayload, operation.ProtectedPayload).SetProperty(item => item.FailureCode, operation.FailureCode)
            .SetProperty(item => item.NextAttemptAt, operation.NextAttemptAt).SetProperty(item => item.AttemptToken, operation.AttemptToken)
            .SetProperty(item => item.LockedUntil, operation.LockedUntil).SetProperty(item => item.CompletedAt, operation.CompletedAt)
            .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    private static IQueryable<AccountDeletionOperationEntity> Eligible(KanbanDbContext db) => db.Database.IsSqlite()
        ? db.AccountDeletionOperations.FromSqlRaw("""
            SELECT * FROM "AccountDeletionOperations"
            WHERE "WorkflowVersion" = 1 AND "Status" IN ('pending', 'processing')
              AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
              AND julianday("NextAttemptAt") <= julianday('now')
              AND ("Stage" = 'billing_confirmation_pending' OR julianday("PayloadExpiresAt") > julianday('now'))
            """)
        : db.Database.IsNpgsql()
            ? db.AccountDeletionOperations.FromSqlRaw("""
                SELECT * FROM "AccountDeletionOperations"
                WHERE "WorkflowVersion" = 1 AND "Status" IN ('pending', 'processing')
                  AND ("LockedUntil" IS NULL OR "LockedUntil" <= clock_timestamp())
                  AND "NextAttemptAt" <= clock_timestamp()
                  AND ("Stage" = 'billing_confirmation_pending' OR "PayloadExpiresAt" > clock_timestamp())
                """)
            : db.AccountDeletionOperations.Where(item => item.WorkflowVersion == AccountDeletionOwnership.WorkflowVersion
            && (item.Status == "pending" || item.Status == "processing")
            && (item.LockedUntil == null || item.LockedUntil <= DateTimeOffset.UtcNow)
            && item.NextAttemptAt <= DateTimeOffset.UtcNow
            && (item.Stage == "billing_confirmation_pending" || item.PayloadExpiresAt > DateTimeOffset.UtcNow));

    private static void ValidateFailureCode(string failureCode)
    {
        if (failureCode.Length > 120 || failureCode.Any(character => character != '_' && !char.IsAsciiLetterOrDigit(character)))
            throw new ArgumentException("A bounded normalized deletion failure code is required.", nameof(failureCode));
    }
}
