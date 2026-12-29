using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class AiAccountingOwnership
{
    public const int WorkflowVersion = 1;
    public const int LeaseSeconds = 120;
    public const int MaximumAttempts = 8;
    public const int MaximumAgeHours = 24;

    public static IQueryable<AiAccountingOperationEntity> Due(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.AiAccountingOperations.FromSqlRaw("""
                SELECT * FROM "AiAccountingOperations"
                WHERE "WorkflowVersion" = 1 AND "RecoveryAttempts" < 8
                    AND julianday("CreatedAt") > julianday('now', '-24 hours')
                    AND "Status" IN ('reservation_pending', 'provider_in_progress', 'response_persisted', 'commit_pending', 'release_pending')
                    AND julianday("NextAttemptAt") <= julianday('now')
                    AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
                """)
            : db.AiAccountingOperations.Where(item => item.WorkflowVersion == WorkflowVersion
                && item.RecoveryAttempts < MaximumAttempts
                && item.CreatedAt > DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours)
                && (item.Status == "reservation_pending" || item.Status == "provider_in_progress"
                    || item.Status == "response_persisted" || item.Status == "commit_pending" || item.Status == "release_pending")
                && item.NextAttemptAt <= DateTimeOffset.UtcNow
                && (item.LockedUntil == null || item.LockedUntil <= DateTimeOffset.UtcNow));

    public static Task<int> ClaimAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AiAccountingOperations"
                SET "AttemptToken" = {token}, "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds'),
                    "RecoveryAttempts" = "RecoveryAttempts" + 1
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "RecoveryAttempts" < 8
                    AND julianday("CreatedAt") > julianday('now', '-24 hours')
                    AND "Status" IN ('reservation_pending', 'provider_in_progress', 'response_persisted', 'commit_pending', 'release_pending')
                    AND julianday("NextAttemptAt") <= julianday('now')
                    AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
                """, cancellationToken);
        }

        return Due(db).Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.AttemptToken, token)
            .SetProperty(item => item.LockedUntil, item => DateTimeOffset.UtcNow.AddSeconds(LeaseSeconds))
            .SetProperty(item => item.RecoveryAttempts, item => item.RecoveryAttempts + 1), cancellationToken);
    }

    public static IQueryable<AiAccountingOperationEntity> Owned(KanbanDbContext db, long id, string token) =>
        db.Database.IsSqlite()
            ? db.AiAccountingOperations.FromSqlInterpolated($"""
                SELECT * FROM "AiAccountingOperations" WHERE "Id" = {id} AND "WorkflowVersion" = 1
                    AND "AttemptToken" = {token} AND julianday("LockedUntil") > julianday('now')
                """)
            : db.AiAccountingOperations.Where(item => item.Id == id && item.WorkflowVersion == WorkflowVersion
                && item.AttemptToken == token && item.LockedUntil > DateTimeOffset.UtcNow);

    public static Task<int> RenewAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AiAccountingOperations" SET "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "AttemptToken" = {token}
                    AND julianday("LockedUntil") > julianday('now')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.LockedUntil, item => DateTimeOffset.UtcNow.AddSeconds(LeaseSeconds)), cancellationToken);
    }

    public static Task<int> LockAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("An AI attempt write requires a transaction.");
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AiAccountingOperations" SET "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "AttemptToken" = {token}
                    AND julianday("LockedUntil") > julianday('now')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static Task<int> DeferAsync(KanbanDbContext db, long id, string token, int delaySeconds,
        string failureCode, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (delaySeconds is < 1 or > 900) throw new ArgumentOutOfRangeException(nameof(delaySeconds));
        if (failureCode.Length > 120) throw new ArgumentOutOfRangeException(nameof(failureCode));
        if (db.Database.IsSqlite())
        {
            var delay = $"+{delaySeconds} seconds";
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AiAccountingOperations" SET "LockedUntil" = NULL, "AttemptToken" = '',
                    "FailureCode" = {failureCode}, "NextAttemptAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', {delay})
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "AttemptToken" = {token}
                    AND julianday("LockedUntil") > julianday('now')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(item => item.AttemptToken, string.Empty)
            .SetProperty(item => item.FailureCode, failureCode)
            .SetProperty(item => item.NextAttemptAt, item => DateTimeOffset.UtcNow.AddSeconds(delaySeconds)), cancellationToken);
    }

    public static IQueryable<AiAccountingOperationEntity> Exhaustible(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.AiAccountingOperations.FromSqlRaw("""
                SELECT * FROM "AiAccountingOperations" WHERE "WorkflowVersion" = 1
                    AND "Status" IN ('reservation_pending', 'provider_in_progress', 'response_persisted', 'commit_pending', 'release_pending')
                    AND ("RecoveryAttempts" >= 8 OR julianday("CreatedAt") <= julianday('now', '-24 hours'))
                    AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
                """)
            : db.AiAccountingOperations.Where(item => item.WorkflowVersion == WorkflowVersion
                && (item.Status == "reservation_pending" || item.Status == "provider_in_progress"
                    || item.Status == "response_persisted" || item.Status == "commit_pending" || item.Status == "release_pending")
                && (item.RecoveryAttempts >= MaximumAttempts || item.CreatedAt <= DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours))
                && (item.LockedUntil == null || item.LockedUntil <= DateTimeOffset.UtcNow));

    public static Task<int> ExhaustAsync(KanbanDbContext db, long id, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AiAccountingOperations" SET "Status" = 'reconciliation_required',
                    "FailureCode" = 'ai_recovery_exhausted', "AttemptToken" = '', "LockedUntil" = NULL
                WHERE "Id" = {id} AND "WorkflowVersion" = 1
                    AND "Status" IN ('reservation_pending', 'provider_in_progress', 'response_persisted', 'commit_pending', 'release_pending')
                    AND ("RecoveryAttempts" >= 8 OR julianday("CreatedAt") <= julianday('now', '-24 hours'))
                    AND ("LockedUntil" IS NULL OR julianday("LockedUntil") <= julianday('now'))
                """, cancellationToken);
        }

        return Exhaustible(db).Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Status, "reconciliation_required")
            .SetProperty(item => item.FailureCode, "ai_recovery_exhausted")
            .SetProperty(item => item.AttemptToken, string.Empty)
            .SetProperty(item => item.LockedUntil, (DateTimeOffset?)null), cancellationToken);
    }

    private static void ValidateToken(string token)
    {
        if (!token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token.AsSpan(3), "N", out _))
            throw new ArgumentException("A fresh versioned AI attempt token is required.", nameof(token));
    }
}
