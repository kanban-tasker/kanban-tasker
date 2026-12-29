using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class FeedbackFinalizationOwnership
{
    public const int LeaseSeconds = 120;

    public static Task<int> ClaimAsync(KanbanDbContext db, long id, int userProfileId, Guid token, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserFeedback" SET "SubmissionState" = 'finalizing', "FinalizationToken" = {token},
                    "FinalizationStartedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "UserProfileId" = {userProfileId}
                    AND ("SubmissionState" = 'pending' OR ("SubmissionState" = 'finalizing'
                        AND julianday("FinalizationStartedAt") <= julianday('now', '-120 seconds')))
                """, cancellationToken);
        }

        return db.UserFeedback.Where(item => item.Id == id && item.UserProfileId == userProfileId &&
            (item.SubmissionState == "pending" || (item.SubmissionState == "finalizing" &&
                item.FinalizationStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-LeaseSeconds))))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.SubmissionState, "finalizing")
                .SetProperty(item => item.FinalizationToken, token)
                .SetProperty(item => item.FinalizationStartedAt, item => DateTimeOffset.UtcNow)
                .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static Task<int> RenewAsync(KanbanDbContext db, long id, Guid token, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserFeedback"
                SET "FinalizationStartedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "SubmissionState" = 'finalizing' AND "FinalizationToken" = {token}
                    AND julianday("FinalizationStartedAt") > julianday('now', '-120 seconds')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.FinalizationStartedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static Task<int> LockOwnedAsync(KanbanDbContext db, long id, Guid token, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserFeedback" SET "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "SubmissionState" = 'finalizing' AND "FinalizationToken" = {token}
                    AND julianday("FinalizationStartedAt") > julianday('now', '-120 seconds')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static IQueryable<UserFeedbackEntity> Owned(KanbanDbContext db, long id, Guid token) =>
        db.Database.IsSqlite()
            ? db.UserFeedback.FromSqlInterpolated($"""
                SELECT * FROM "UserFeedback" WHERE "Id" = {id}
                    AND "SubmissionState" = 'finalizing' AND "FinalizationToken" = {token}
                    AND julianday("FinalizationStartedAt") > julianday('now', '-120 seconds')
                """)
            : db.UserFeedback.Where(item => item.Id == id && item.SubmissionState == "finalizing" &&
                item.FinalizationToken == token && item.FinalizationStartedAt > DateTimeOffset.UtcNow.AddSeconds(-LeaseSeconds));

    public static IQueryable<UserFeedbackEntity> Stale(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.UserFeedback.FromSqlRaw("""
                SELECT * FROM "UserFeedback" WHERE "SubmissionState" = 'finalizing'
                    AND julianday("FinalizationStartedAt") <= julianday('now', '-120 seconds')
                """)
            : db.UserFeedback.Where(item => item.SubmissionState == "finalizing" &&
                item.FinalizationStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-LeaseSeconds));

    public static Task<int> RecoverStaleAsync(KanbanDbContext db, long id, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserFeedback" SET "SubmissionState" = 'pending', "FinalizationToken" = NULL,
                    "FinalizationStartedAt" = NULL, "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "SubmissionState" = 'finalizing'
                    AND julianday("FinalizationStartedAt") <= julianday('now', '-120 seconds')
                """, cancellationToken);
        }

        return Stale(db).Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.SubmissionState, "pending")
            .SetProperty(item => item.FinalizationToken, (Guid?)null)
            .SetProperty(item => item.FinalizationStartedAt, (DateTimeOffset?)null)
            .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }

    public static Task<int> FinishAsync(KanbanDbContext db, long id, Guid token, string state, CancellationToken cancellationToken)
    {
        if (state is not ("completed" or "pending" or "failed")) throw new ArgumentOutOfRangeException(nameof(state));
        var completed = state == "completed";
        if (db.Database.IsSqlite())
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserFeedback" SET "SubmissionState" = {state}, "FinalizationToken" = NULL,
                    "FinalizationStartedAt" = NULL, "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                    "CompletedAt" = CASE WHEN {completed} THEN strftime('%Y-%m-%d %H:%M:%f+00:00', 'now') ELSE "CompletedAt" END
                WHERE "Id" = {id} AND "SubmissionState" = 'finalizing' AND "FinalizationToken" = {token}
                    AND julianday("FinalizationStartedAt") > julianday('now', '-120 seconds')
                """, cancellationToken);
        }

        return Owned(db, id, token).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.SubmissionState, state)
            .SetProperty(item => item.FinalizationToken, (Guid?)null)
            .SetProperty(item => item.FinalizationStartedAt, (DateTimeOffset?)null)
            .SetProperty(item => item.CompletedAt, item => completed ? DateTimeOffset.UtcNow : item.CompletedAt)
            .SetProperty(item => item.UpdatedAt, item => DateTimeOffset.UtcNow), cancellationToken);
    }
}
