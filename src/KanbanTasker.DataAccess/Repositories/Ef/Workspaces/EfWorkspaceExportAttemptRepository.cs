using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfWorkspaceExportAttemptRepository(IDbContextFactory<KanbanDbContext> factory) : IWorkspaceExportAttemptRepository
{
    public async Task<IReadOnlyList<Guid>> FindDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 25);
        await using var db = await CreateAsync(cancellationToken);
        if (db.Database.IsSqlite())
        {
            return await Eligible(db).Select(job => job.Id).Take(batchSize).ToListAsync(cancellationToken);
        }

        return await Eligible(db).OrderBy(job => job.NextAttemptAt).ThenBy(job => job.Id)
            .Select(job => job.Id).Take(batchSize).ToListAsync(cancellationToken);
    }

    public async Task<WorkspaceExportJobEntity?> TryClaimAsync(Guid id, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        var attemptToken = "v1:" + Guid.NewGuid().ToString("N");
        await using var db = await CreateAsync(cancellationToken);
        var changed = db.Database.IsSqlite()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "Status" = 'processing', "LockedBy" = {attemptToken},
                    "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {leaseSeconds} || ' seconds'),
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id}
                  AND julianday("ExpiresAt") > julianday('now')
                  AND (("Status" = 'queued' AND julianday("NextAttemptAt") <= julianday('now'))
                    OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
                """, cancellationToken)
            : await Eligible(db).Where(job => job.Id == id).ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "processing")
                .SetProperty(job => job.LockedBy, attemptToken)
                .SetProperty(job => job.LockedUntil, job => DateTimeOffset.UtcNow.AddSeconds(leaseSeconds))
                .SetProperty(job => job.UpdatedAt, job => DateTimeOffset.UtcNow), cancellationToken);
        if (changed != 1) return null;
        return await Owned(db, id, attemptToken).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> RenewAsync(Guid id, string attemptToken, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        ValidateToken(attemptToken);
        await using var db = await CreateAsync(cancellationToken);
        if (db.Database.IsSqlite())
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "LockedUntil" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {leaseSeconds} || ' seconds')
                WHERE "Id" = {id} AND "Status" = 'processing' AND "LockedBy" = {attemptToken}
                    AND julianday("LockedUntil") > julianday('now')
                    AND julianday("ExpiresAt") > julianday('now')
                """, cancellationToken) == 1;
        }

        return await Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.LockedUntil, job => DateTimeOffset.UtcNow.AddSeconds(leaseSeconds)), cancellationToken) == 1;
    }

    public async Task<bool> CompleteAsync(Guid id, string attemptToken, WorkspaceExportArtifact artifact, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        ArgumentOutOfRangeException.ThrowIfLessThan(artifact.SizeBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(artifact.RetentionHours, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(artifact.RetentionHours, 168);
        if (string.IsNullOrWhiteSpace(artifact.BlobName) || artifact.BlobName.Length > 1024 ||
            artifact.Sha256.Length != 64 || artifact.Sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("A complete export artifact is required.", nameof(artifact));
        }

        await using var db = await CreateAsync(cancellationToken);
        if (db.Database.IsSqlite())
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "Status" = 'completed', "BlobName" = {artifact.BlobName}, "SizeBytes" = {artifact.SizeBytes},
                    "Sha256" = {artifact.Sha256}, "CompletedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'),
                    "ExpiresAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {artifact.RetentionHours} || ' hours'),
                    "LockedBy" = '', "LockedUntil" = NULL
                WHERE "Id" = {id} AND "Status" = 'processing' AND "LockedBy" = {attemptToken}
                    AND julianday("LockedUntil") > julianday('now')
                    AND julianday("ExpiresAt") > julianday('now')
                """, cancellationToken) == 1;
        }

        return await Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.Status, "completed")
            .SetProperty(job => job.BlobName, artifact.BlobName)
            .SetProperty(job => job.SizeBytes, artifact.SizeBytes)
            .SetProperty(job => job.Sha256, artifact.Sha256)
            .SetProperty(job => job.CompletedAt, job => DateTimeOffset.UtcNow)
            .SetProperty(job => job.UpdatedAt, job => DateTimeOffset.UtcNow)
            .SetProperty(job => job.ExpiresAt, job => DateTimeOffset.UtcNow.AddHours(artifact.RetentionHours))
            .SetProperty(job => job.LockedBy, string.Empty)
            .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null), cancellationToken) == 1;
    }

    public async Task<bool> FailAsync(Guid id, string attemptToken, WorkspaceExportFailure failure, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.AttemptCount, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.RetrySeconds, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failure.RetrySeconds, 1800);
        if (string.IsNullOrWhiteSpace(failure.Code) || failure.Code.Length > 120 || failure.Message.Length > 500)
        {
            throw new ArgumentException("A bounded export failure is required.", nameof(failure));
        }

        await using var db = await CreateAsync(cancellationToken);
        var status = failure.IsTerminal ? "failed" : "queued";
        if (db.Database.IsSqlite())
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "WorkspaceExportJobs"
                SET "Status" = {status}, "AttemptCount" = {failure.AttemptCount},
                    "NextAttemptAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {failure.RetrySeconds} || ' seconds'),
                    "LockedBy" = '', "LockedUntil" = NULL, "LastErrorCode" = {failure.Code}, "LastErrorMessage" = {failure.Message},
                    "UpdatedAt" = strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')
                WHERE "Id" = {id} AND "Status" = 'processing' AND "LockedBy" = {attemptToken}
                    AND julianday("LockedUntil") > julianday('now')
                    AND julianday("ExpiresAt") > julianday('now')
                """, cancellationToken) == 1;
        }

        return await Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.Status, status)
            .SetProperty(job => job.AttemptCount, failure.AttemptCount)
            .SetProperty(job => job.NextAttemptAt, job => DateTimeOffset.UtcNow.AddSeconds(failure.RetrySeconds))
            .SetProperty(job => job.LockedBy, string.Empty)
            .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(job => job.LastErrorCode, failure.Code)
            .SetProperty(job => job.LastErrorMessage, failure.Message)
            .SetProperty(job => job.UpdatedAt, job => DateTimeOffset.UtcNow), cancellationToken) == 1;
    }

    private static IQueryable<WorkspaceExportJobEntity> Eligible(KanbanDbContext db) => db.Database.IsSqlite()
        ? db.WorkspaceExportJobs.FromSqlRaw("""
            SELECT * FROM "WorkspaceExportJobs"
            WHERE julianday("ExpiresAt") > julianday('now')
              AND (("Status" = 'queued' AND julianday("NextAttemptAt") <= julianday('now'))
                OR ("Status" = 'processing' AND julianday("LockedUntil") <= julianday('now')))
            ORDER BY julianday("NextAttemptAt"), "Id"
            """)
        : db.WorkspaceExportJobs.Where(job =>
            job.ExpiresAt > DateTimeOffset.UtcNow &&
            ((job.Status == "queued" && job.NextAttemptAt <= DateTimeOffset.UtcNow) ||
             (job.Status == "processing" && job.LockedUntil <= DateTimeOffset.UtcNow)));

    private static IQueryable<WorkspaceExportJobEntity> Owned(KanbanDbContext db, Guid id, string attemptToken)
    {
        ValidateToken(attemptToken);
        return db.Database.IsSqlite()
            ? db.WorkspaceExportJobs.FromSqlInterpolated($"""
                SELECT * FROM "WorkspaceExportJobs"
                WHERE "Id" = {id} AND "Status" = 'processing' AND "LockedBy" = {attemptToken}
                    AND julianday("LockedUntil") > julianday('now')
                    AND julianday("ExpiresAt") > julianday('now')
                """)
            : db.WorkspaceExportJobs.Where(job => job.Id == id && job.Status == "processing" &&
                job.LockedBy == attemptToken && job.LockedUntil > DateTimeOffset.UtcNow &&
                job.ExpiresAt > DateTimeOffset.UtcNow);
    }

    private async Task<KanbanDbContext> CreateAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static void ValidateToken(string token)
    {
        if (token.Length != 35 || !token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token[3..], "N", out _))
        {
            throw new ArgumentException("A fresh export attempt token is required.", nameof(token));
        }
    }

    private static void ValidateLease(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, 3600);
    }
}
