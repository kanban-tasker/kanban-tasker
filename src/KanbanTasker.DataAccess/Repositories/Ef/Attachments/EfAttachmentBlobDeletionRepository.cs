using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAttachmentBlobDeletionRepository(IDbContextFactory<KanbanDbContext> factory) : IAttachmentBlobDeletionRepository
{
    public async Task<IReadOnlyList<int>> FindDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 250);
        await using var db = await CreateAsync(cancellationToken);
        return await Eligible(db).OrderBy(job => job.Status == "queued" ? job.NextAttemptAt : job.LockedUntil)
            .ThenBy(job => job.Id)
            .Select(job => job.Id).Take(batchSize).ToListAsync(cancellationToken);
    }

    public async Task<AttachmentBlobDeletionJobEntity?> TryClaimAsync(int jobId, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        var attemptToken = "v1:" + Guid.NewGuid().ToString("N");
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var changed = await Eligible(db).Where(job => job.Id == jobId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "processing")
                .SetProperty(job => job.LockedBy, attemptToken)
                .SetProperty(job => job.LockedUntil, job => DateTime.UtcNow.AddSeconds(leaseSeconds))
                .SetProperty(job => job.UpdatedAt, now), cancellationToken);
        if (changed != 1) return null;

        return await Owned(db, jobId, attemptToken).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> RenewAsync(int jobId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        await using var db = await CreateAsync(cancellationToken);
        return await Owned(db, jobId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.LockedUntil, job => DateTime.UtcNow.AddSeconds(leaseSeconds)), cancellationToken) == 1;
    }

    public async Task<bool> CompleteAsync(int jobId, string attemptToken, CancellationToken cancellationToken)
    {
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        return await Owned(db, jobId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.Status, "completed")
            .SetProperty(job => job.LockedBy, string.Empty)
            .SetProperty(job => job.LockedUntil, (DateTime?)null)
            .SetProperty(job => job.CompletedAt, now)
            .SetProperty(job => job.UpdatedAt, now), cancellationToken) == 1;
    }

    public async Task<bool> FailAsync(int jobId, string attemptToken, BlobDeletionFailure failure, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.AttemptCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.RetrySeconds, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failure.RetrySeconds, 86400);
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        return await Owned(db, jobId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.Status, failure.IsTerminal ? "failed" : "queued")
            .SetProperty(job => job.AttemptCount, failure.AttemptCount)
            .SetProperty(job => job.NextAttemptAt, job => failure.IsTerminal
                ? job.NextAttemptAt : DateTime.UtcNow.AddSeconds(failure.RetrySeconds))
            .SetProperty(job => job.LockedBy, string.Empty)
            .SetProperty(job => job.LockedUntil, (DateTime?)null)
            .SetProperty(job => job.LastErrorCode, "blob_delete_failed")
            .SetProperty(job => job.LastErrorMessage, "The attachment could not be deleted.")
            .SetProperty(job => job.UpdatedAt, now), cancellationToken) == 1;
    }

    // UtcNow stays inside each translated expression: ownership uses database time
    // at the conditional statement, not a process clock or an earlier time query.
    private static IQueryable<AttachmentBlobDeletionJobEntity> Eligible(KanbanDbContext db) =>
        db.AttachmentBlobDeletionJobs.Where(job =>
            (job.Status == "queued" && job.NextAttemptAt <= DateTime.UtcNow) ||
            (job.Status == "processing" && job.LockedUntil != null && job.LockedUntil <= DateTime.UtcNow));

    private static IQueryable<AttachmentBlobDeletionJobEntity> Owned(KanbanDbContext db, int jobId, string attemptToken)
    {
        if (string.IsNullOrWhiteSpace(attemptToken) || attemptToken.Length != 35 || !attemptToken.StartsWith("v1:", StringComparison.Ordinal) ||
            !Guid.TryParseExact(attemptToken[3..], "N", out _))
        {
            throw new ArgumentException("A current blob deletion attempt token is required.", nameof(attemptToken));
        }

        return db.AttachmentBlobDeletionJobs.Where(job => job.Id == jobId &&
            job.Status == "processing" && job.LockedBy == attemptToken && job.LockedUntil > DateTime.UtcNow);
    }

    private async Task<KanbanDbContext> CreateAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static void ValidateLease(int leaseSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(leaseSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(leaseSeconds, 3600);
    }
}
