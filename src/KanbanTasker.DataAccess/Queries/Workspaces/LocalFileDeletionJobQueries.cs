using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class LocalFileDeletionJobQueries
{
    public static Task<List<LocalFileDeletionJobEntity>> GetDueAsync(
        KanbanDbContext db,
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken = default)
        => BuildDueQuery(db, now, batchSize).ToListAsync(cancellationToken);

    public static IQueryable<LocalFileDeletionJobEntity> BuildDueQuery(
        KanbanDbContext db,
        DateTimeOffset now,
        int batchSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        now = now.ToUniversalTime();
        const string queued = "queued";
        if (db.Database.IsSqlite())
        {
            return db.LocalFileDeletionJobs
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM "LocalFileDeletionJobs"
                    WHERE "Status" = {queued}
                      AND julianday("NextAttemptAt") <= julianday({now})
                    ORDER BY julianday("NextAttemptAt"), "Id"
                    LIMIT {batchSize}
                    """)
                .AsTracking();
        }

        return db.LocalFileDeletionJobs
            .Where(job => job.Status == queued && job.NextAttemptAt <= now)
            .OrderBy(job => job.NextAttemptAt)
            .ThenBy(job => job.Id)
            .Take(batchSize);
    }
}
