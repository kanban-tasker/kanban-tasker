using KanbanTasker.DataAccess;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Attachments;

public sealed partial class AttachmentBlobDeletionQueue(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IAttachmentStorage attachmentStorage,
    IOptions<AttachmentOptions> options,
    ILogger<AttachmentBlobDeletionQueue> logger,
    IAttachmentBlobDeletionRepository deletionRepository,
    IWorkerShutdown? shutdown = null) : IAttachmentBlobDeletionQueue
{
    public const string QueuedStatus = "queued";
    public const string ProcessingStatus = "processing";
    public const string CompletedStatus = "completed";
    public const string FailedStatus = "failed";

    private readonly SemaphoreSlim processingGate = new(1, 1);

    public async Task EnqueueAsync(
        KanbanDbContext db,
        string blobName,
        int? attachmentId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        blobName = NormalizeBlobName(blobName);
        if (blobName.Length == 0)
        {
            return;
        }

        if (HasTrackedNonCompletedJob(db, blobName) ||
            await db.AttachmentBlobDeletionJobs.AnyAsync(
                job => job.BlobName == blobName && job.Status != CompletedStatus,
                cancellationToken))
        {
            return;
        }

        if (await db.AttachmentBlobDeletionJobs.AnyAsync(
                job => job.BlobName == blobName && job.Status == CompletedStatus,
                cancellationToken))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        db.AttachmentBlobDeletionJobs.Add(new AttachmentBlobDeletionJobEntity
        {
            BlobName = blobName,
            AttachmentId = attachmentId,
            Reason = NormalizeReason(reason),
            Status = QueuedStatus,
            NextAttemptAt = await DatabaseClock.GetUtcNowAsync(db, cancellationToken),
            CreatedAt = now,
            UpdatedAt = now
        });
    }

    public async Task EnqueueAsync(
        string blobName,
        int? attachmentId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await EnqueueAsync(db, blobName, attachmentId, reason, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> ProcessDueJobsAsync(
        string workerId,
        CancellationToken cancellationToken = default)
    {
        // The public worker identifier is retained for compatibility. Ownership is
        // always a fresh repository-issued attempt token, never a process name.
        if (!await processingGate.WaitAsync(0, cancellationToken))
        {
            return 0;
        }

        try
        {
            return await ProcessBatchAsync(cancellationToken);
        }
        finally
        {
            processingGate.Release();
        }
    }

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var cleanup = options.Value.BlobDeletionCleanup;
        var batchSize = Math.Clamp(cleanup.BatchSize <= 0 ? 25 : cleanup.BatchSize, 1, 250);
        var leaseSeconds = Math.Clamp(cleanup.LockMinutes <= 0 ? 2 : cleanup.LockMinutes, 1, 60) * 60;
        var candidates = await deletionRepository.FindDueAsync(batchSize, claims.Token);
        var processed = 0;

        foreach (var jobId in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            var job = await deletionRepository.TryClaimAsync(jobId, leaseSeconds, claims.Token);
            if (job is null)
            {
                continue;
            }

            await ProcessWithOwnershipAsync(job, leaseSeconds, cancellationToken);
            processed++;
        }

        return processed;
    }

    private async Task ProcessClaimedJobAsync(
        AttachmentBlobDeletionJobEntity job,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await attachmentStorage.DeleteAsync(job.BlobName, cancellationToken);
            await MarkCompletedAsync(job, cancellationToken);
        }
        catch (AttachmentStorageNotFoundException)
        {
            await MarkCompletedAsync(job, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Attachment blob deletion failed. JobId={JobId}; AttemptCount={AttemptCount}; ErrorType={ErrorType}",
                job.Id, job.AttemptCount + 1, exception.GetType().Name);
            await MarkFailedOrRetryAsync(job, cancellationToken);
        }
    }

    private async Task MarkCompletedAsync(AttachmentBlobDeletionJobEntity job, CancellationToken cancellationToken)
    {
        if (!await deletionRepository.CompleteAsync(job.Id, job.LockedBy, cancellationToken))
        {
            logger.LogWarning("Attachment deletion completion lost ownership. JobId={JobId}", job.Id);
        }
    }

    private async Task MarkFailedOrRetryAsync(AttachmentBlobDeletionJobEntity job, CancellationToken cancellationToken)
    {
        var cleanup = options.Value.BlobDeletionCleanup;
        var maxAttempts = Math.Clamp(cleanup.MaxAttempts <= 0 ? 10 : cleanup.MaxAttempts, 1, 100);
        var attemptCount = job.AttemptCount + 1;
        var failure = new BlobDeletionFailure(attemptCount, attemptCount >= maxAttempts,
            (int)GetBackoff(attemptCount).TotalSeconds);

        if (!await deletionRepository.FailAsync(job.Id, job.LockedBy, failure, cancellationToken))
        {
            logger.LogWarning("Attachment deletion failure lost ownership. JobId={JobId}", job.Id);
        }
    }

    private static TimeSpan GetBackoff(int attemptCount)
    {
        var exponent = Math.Clamp(attemptCount - 1, 0, 12);
        var minutes = Math.Min(5 * Math.Pow(2, exponent), 24 * 60);
        return TimeSpan.FromMinutes(minutes);
    }

    private static bool HasTrackedNonCompletedJob(KanbanDbContext db, string blobName) =>
        db.ChangeTracker.Entries<AttachmentBlobDeletionJobEntity>()
            .Any(entry =>
                entry.State != EntityState.Deleted &&
                entry.Entity.BlobName == blobName &&
                entry.Entity.Status != CompletedStatus);

    private static string NormalizeBlobName(string blobName) =>
        string.IsNullOrWhiteSpace(blobName) ? string.Empty : blobName.Trim();

    private static string NormalizeReason(string reason)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason.Trim();
        return reason.Length > 120 ? reason[..120] : reason;
    }
}
