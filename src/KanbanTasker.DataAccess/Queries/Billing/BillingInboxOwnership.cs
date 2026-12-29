using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class BillingInboxOwnership
{
    public const int LeaseSeconds = 120;
    public const int MaximumAttempts = 8;
    public const int MaximumAgeHours = 24;

    public static IQueryable<BillingProductEventInboxEntity> Exhaustible(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.BillingProductEventInboxMessages.FromSqlRaw("""
                SELECT * FROM "BillingProductEventInbox" WHERE "WorkflowVersion" = 1
                    AND ("Status" IN ('accepted', 'failed') OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
                    AND ("AttemptCount" >= 8 OR julianday("CreatedAt") <= julianday('now', '-24 hours'))
                """)
            : db.BillingProductEventInboxMessages.Where(item => item.WorkflowVersion == 1 &&
                (item.Status == "accepted" || item.Status == "failed" || (item.Status == "processing" && item.LockedUntil <= DateTimeOffset.UtcNow)) &&
                (item.AttemptCount >= MaximumAttempts || item.CreatedAt <= DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours)));

    public static IQueryable<BillingProductEventInboxEntity> Due(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.BillingProductEventInboxMessages.FromSqlRaw("""
                SELECT * FROM "BillingProductEventInbox"
                WHERE "WorkflowVersion" = 1 AND "AttemptCount" < 8
                    AND julianday("CreatedAt") > julianday('now', '-24 hours')
                    AND ((("Status" = 'accepted' OR "Status" = 'failed') AND julianday("NextAttemptAt") <= julianday('now'))
                        OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
                """)
            : db.BillingProductEventInboxMessages.Where(item => item.WorkflowVersion == 1 && item.AttemptCount < MaximumAttempts &&
                item.CreatedAt > DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours) &&
                (((item.Status == "accepted" || item.Status == "failed") && item.NextAttemptAt <= DateTimeOffset.UtcNow) ||
                 (item.Status == "processing" && item.LockedUntil <= DateTimeOffset.UtcNow)));

    public static Task<int> ClaimAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "BillingProductEventInbox" SET "Status" = 'processing', "LockedBy" = {token},
                    "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds'),
                    "AttemptCount" = "AttemptCount" + 1
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "AttemptCount" < 8
                    AND julianday("CreatedAt") > julianday('now', '-24 hours')
                    AND ((("Status" = 'accepted' OR "Status" = 'failed') AND julianday("NextAttemptAt") <= julianday('now'))
                        OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
                """, cancellationToken);
        }

        return Due(db).Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Status, "processing")
            .SetProperty(item => item.LockedBy, token)
            .SetProperty(item => item.LockedUntil, item => DateTimeOffset.UtcNow.AddSeconds(LeaseSeconds))
            .SetProperty(item => item.AttemptCount, item => item.AttemptCount + 1), cancellationToken);
    }

    public static IQueryable<BillingProductEventInboxEntity> Owned(KanbanDbContext db, long id, string token) =>
        db.Database.IsSqlite()
            ? db.BillingProductEventInboxMessages.FromSqlInterpolated($"""
                SELECT * FROM "BillingProductEventInbox" WHERE "Id" = {id} AND "WorkflowVersion" = 1
                    AND "Status" = 'processing' AND "LockedBy" = {token} AND julianday("LockedUntil") > julianday('now')
                """)
            : db.BillingProductEventInboxMessages.Where(item => item.Id == id && item.WorkflowVersion == 1 &&
                item.Status == "processing" && item.LockedBy == token && item.LockedUntil > DateTimeOffset.UtcNow);

    public static Task<int> CompleteAsync(KanbanDbContext db, long id, string token, string note, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (note.Length > 1000) throw new ArgumentOutOfRangeException(nameof(note));
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "BillingProductEventInbox" SET "Status" = 'processed', "LockedBy" = '', "LockedUntil" = NULL,
                    "ProcessedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'), "LastErrorMessage" = {note}
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing' AND "LockedBy" = {token}
                    AND julianday("LockedUntil") > julianday('now')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Status, "processed")
            .SetProperty(item => item.LockedBy, string.Empty)
            .SetProperty(item => item.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(item => item.ProcessedAt, item => DateTimeOffset.UtcNow)
            .SetProperty(item => item.LastErrorMessage, note), cancellationToken);
    }

    public static Task<int> FailAsync(KanbanDbContext db, long id, string token, int delaySeconds, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        ArgumentOutOfRangeException.ThrowIfLessThan(delaySeconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delaySeconds, 900);
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "BillingProductEventInbox"
                SET "Status" = CASE WHEN "AttemptCount" >= 8 OR julianday("CreatedAt") <= julianday('now', '-24 hours') THEN 'exhausted' ELSE 'failed' END,
                    "LockedBy" = '', "LockedUntil" = NULL,
                    "NextAttemptAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {delaySeconds} || ' seconds'),
                    "LastErrorMessage" = 'Billing event side effects failed.'
                WHERE "Id" = {id} AND "WorkflowVersion" = 1 AND "Status" = 'processing' AND "LockedBy" = {token}
                    AND julianday("LockedUntil") > julianday('now')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Status, item => item.AttemptCount >= MaximumAttempts ||
                item.CreatedAt <= DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours) ? "exhausted" : "failed")
            .SetProperty(item => item.LockedBy, string.Empty)
            .SetProperty(item => item.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(item => item.NextAttemptAt, item => DateTimeOffset.UtcNow.AddSeconds(delaySeconds))
            .SetProperty(item => item.LastErrorMessage, "Billing event side effects failed."), cancellationToken);
    }

    public static Task<int> ExhaustAsync(KanbanDbContext db, long id, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "BillingProductEventInbox" SET "Status" = 'exhausted', "LockedBy" = '', "LockedUntil" = NULL,
                    "LastErrorMessage" = 'Billing event recovery requires operator review.'
                WHERE "Id" = {id} AND "WorkflowVersion" = 1
                    AND ("Status" IN ('accepted', 'failed') OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
                    AND ("AttemptCount" >= 8 OR julianday("CreatedAt") <= julianday('now', '-24 hours'))
                """, cancellationToken);
        }

        return db.BillingProductEventInboxMessages.Where(item => item.Id == id && item.WorkflowVersion == 1 &&
            (item.Status == "accepted" || item.Status == "failed" || (item.Status == "processing" && item.LockedUntil <= DateTimeOffset.UtcNow)) &&
            (item.AttemptCount >= MaximumAttempts || item.CreatedAt <= DateTimeOffset.UtcNow.AddHours(-MaximumAgeHours)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, "exhausted")
                .SetProperty(item => item.LockedBy, string.Empty)
                .SetProperty(item => item.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorMessage, "Billing event recovery requires operator review."), cancellationToken);
    }

    private static void ValidateToken(string token)
    {
        if (token.Length != 35 || !token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token[3..], "N", out _))
        {
            throw new ArgumentException("A versioned Billing inbox attempt is required.", nameof(token));
        }
    }
}
