using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Short, transactional state changes coordinated with the blob-deletion outbox.</summary>
public static class WorkspaceExportTransitions
{
    public static async Task<bool> CancelAsync(KanbanDbContext db, Guid id, int userProfileId, CancellationToken cancellationToken)
    {
        RequireTransaction(db);
        if (db.Database.IsSqlite())
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "Status" = 'canceled', "LockedBy" = '', "LockedUntil" = NULL,
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "RequestedByUserProfileId" = {userProfileId}
                    AND ("Status" = 'queued' OR "Status" = 'processing')
                """, cancellationToken) == 1;
        }

        return await db.WorkspaceExportJobs.Where(job => job.Id == id && job.RequestedByUserProfileId == userProfileId &&
                (job.Status == "queued" || job.Status == "processing"))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "canceled")
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAt, job => DateTimeOffset.UtcNow), cancellationToken) == 1;
    }

    public static async Task<bool> ExpireAsync(KanbanDbContext db, Guid id, CancellationToken cancellationToken)
    {
        RequireTransaction(db);
        if (db.Database.IsSqlite())
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "Status" = 'expired', "LockedBy" = '', "LockedUntil" = NULL,
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "Status" <> 'expired' AND julianday("ExpiresAt") <= julianday('now')
                """, cancellationToken) == 1;
        }

        return await db.WorkspaceExportJobs.Where(job => job.Id == id && job.Status != "expired" && job.ExpiresAt <= DateTimeOffset.UtcNow)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "expired")
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAt, job => DateTimeOffset.UtcNow), cancellationToken) == 1;
    }

    private static void RequireTransaction(KanbanDbContext db)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Export cancellation/expiry must commit with its deletion outbox.");
        }
    }
}
