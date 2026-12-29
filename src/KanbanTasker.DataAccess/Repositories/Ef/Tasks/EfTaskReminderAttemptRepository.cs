using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTaskReminderAttemptRepository(IDbContextFactory<KanbanDbContext> factory) : ITaskReminderAttemptRepository
{
    public async Task<IReadOnlyList<long>> FindDueAsync(DateTime now, DateTime freshnessCutoff, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 250);
        await using var db = await CreateAsync(cancellationToken);
        return await Eligible(db, now, freshnessCutoff).OrderBy(job => job.NextAttemptAt).ThenBy(job => job.Id)
            .Select(job => job.Id).Take(limit).ToListAsync(cancellationToken);
    }

    public async Task<TaskReminderJobEntity?> TryClaimAsync(long id, DateTime now, DateTime freshnessCutoff, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        var token = "v1:" + Guid.NewGuid().ToString("N");
        await using var db = await CreateAsync(cancellationToken);
        var changed = await Eligible(db, now, freshnessCutoff).Where(job => job.Id == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "processing")
                .SetProperty(job => job.LockedBy, token)
                .SetProperty(job => job.LockedUntil, job => DateTime.UtcNow.AddSeconds(leaseSeconds))
                .SetProperty(job => job.UpdatedAt, job => DateTime.UtcNow), cancellationToken);
        return changed == 1
            ? await Owned(db, id, token).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            : null;
    }

    public async Task<bool> RenewAsync(long id, string attemptToken, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        ValidateToken(attemptToken);
        await using var db = await CreateAsync(cancellationToken);
        return await Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.LockedUntil, job => DateTime.UtcNow.AddSeconds(leaseSeconds)), cancellationToken) == 1;
    }

    public async Task<bool> CanDeliverAsync(long id, string attemptToken, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        await using var db = await CreateAsync(cancellationToken);
        return await Deliverable(Owned(db, id, attemptToken)).AnyAsync(cancellationToken);
    }

    public async Task<bool> RecordDeliveryAsync(long id, string attemptToken, ReminderDeliveryReceipt receipt, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        ArgumentNullException.ThrowIfNull(receipt);
        if (!Enum.IsDefined(receipt.Outcome)) throw new ArgumentOutOfRangeException(nameof(receipt));
        await using var db = await CreateAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Lock the owned job before persisting either endpoint state or its receipt.
        // Keep provider backoff even if this worker loses its lease before rescheduling.
        // No external provider request runs in this transaction.
        var notBefore = receipt.RetryNotBeforeUtc;
        if (await Owned(db, id, attemptToken).ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.NextAttemptAt,
                    job => notBefore > job.NextAttemptAt ? notBefore ?? job.NextAttemptAt : job.NextAttemptAt)
                .SetProperty(job => job.UpdatedAt, job => DateTime.UtcNow), cancellationToken) != 1)
        {
            return false;
        }

        var endpointId = await UpdateEndpointAsync(db, id, receipt, cancellationToken);
        db.NotificationDeliveryAttempts.Add(new NotificationDeliveryAttemptEntity
        {
            TaskReminderJobId = id,
            PushEndpointId = endpointId,
            Provider = Bounded(receipt.Provider, 32),
            Outcome = OutcomeName(receipt.Outcome),
            ErrorCode = Bounded(receipt.ErrorCode, 120),
            ErrorMessage = Bounded(receipt.ErrorMessage, 500),
            CreatedAt = await DatabaseClock.GetUtcNowAsync(db, cancellationToken)
        });
        await db.SaveChangesAsync(cancellationToken);
        if (!await Owned(db, id, attemptToken).AnyAsync(cancellationToken)) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> TransitionAsync(long id, string attemptToken, ReminderAttemptTransition transition, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        ArgumentNullException.ThrowIfNull(transition);
        if (!Enum.IsDefined(transition.Disposition)) throw new ArgumentOutOfRangeException(nameof(transition));
        ArgumentOutOfRangeException.ThrowIfNegative(transition.AttemptCount);
        await using var db = await CreateAsync(cancellationToken);
        var query = Owned(db, id, attemptToken);
        if (transition.Disposition is not (ReminderAttemptDisposition.Canceled or ReminderAttemptDisposition.Expired))
        {
            query = query.Where(job => job.Workspace != null && job.Workspace.ArchivedAt == null);
        }

        var code = Bounded(transition.ErrorCode, 120);
        var message = Bounded(transition.ErrorMessage, 500);
        if (transition.Disposition == ReminderAttemptDisposition.Retry)
        {
            if (transition.NextAttemptAt is not { } next) throw new ArgumentException("Retry time is required.", nameof(transition));
            return await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, "scheduled")
                .SetProperty(job => job.AttemptCount, transition.AttemptCount)
                .SetProperty(job => job.NextAttemptAt, job => next > job.NextAttemptAt ? next : job.NextAttemptAt)
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTime?)null)
                .SetProperty(job => job.LastErrorCode, code)
                .SetProperty(job => job.LastErrorMessage, message)
                .SetProperty(job => job.UpdatedAt, job => DateTime.UtcNow), cancellationToken) == 1;
        }

        var delivered = transition.Disposition == ReminderAttemptDisposition.Delivered;
        if (delivered)
        {
            query = query.Where(job => db.NotificationDeliveryAttempts.Any(receipt =>
                receipt.TaskReminderJobId == job.Id && receipt.Outcome == "delivered"));
        }
        var canceled = transition.Disposition is ReminderAttemptDisposition.Expired or ReminderAttemptDisposition.Canceled;
        var status = transition.Disposition switch
        {
            ReminderAttemptDisposition.Delivered => "delivered",
            ReminderAttemptDisposition.Failed => "failed",
            ReminderAttemptDisposition.Skipped => "skipped",
            ReminderAttemptDisposition.Expired => "expired",
            ReminderAttemptDisposition.Canceled => "canceled",
            _ => throw new ArgumentOutOfRangeException(nameof(transition))
        };
        return await query.ExecuteUpdateAsync(setters => setters
            .SetProperty(job => job.Status, status)
            .SetProperty(job => job.DeliveredAt, job => delivered ? DateTime.UtcNow : (DateTime?)null)
            .SetProperty(job => job.CanceledAt, job => canceled ? DateTime.UtcNow : (DateTime?)null)
            .SetProperty(job => job.LockedBy, string.Empty)
            .SetProperty(job => job.LockedUntil, (DateTime?)null)
            .SetProperty(job => job.LastErrorCode, code)
            .SetProperty(job => job.LastErrorMessage, message)
            .SetProperty(job => job.UpdatedAt, job => DateTime.UtcNow), cancellationToken) == 1;
    }

    private static async Task<long?> UpdateEndpointAsync(KanbanDbContext db, long jobId, ReminderDeliveryReceipt receipt, CancellationToken cancellationToken)
    {
        if (receipt.EndpointId is not { } endpointId) return null;
        var device = db.NotificationPushEndpoints.Where(endpoint => endpoint.Id == endpointId &&
            endpoint.Provider == receipt.Provider && (receipt.DeviceId == null || endpoint.DeviceId == receipt.DeviceId) &&
            db.TaskReminderJobs.Any(job => job.Id == jobId && job.UserProfileId == endpoint.UserProfileId));
        var endpoints = device.Where(endpoint => endpoint.Status == "active" &&
            endpoint.Address == receipt.Address && endpoint.SubscriptionJson == receipt.SubscriptionJson &&
            (receipt.ApnsMetadataJson == null || endpoint.MetadataJson == receipt.ApnsMetadataJson));

        int changed;
        if (receipt.Outcome == ReminderDeliveryOutcome.Delivered)
        {
            changed = await endpoints.ExecuteUpdateAsync(setters => setters
                .SetProperty(endpoint => endpoint.LastDeliveryAt, endpoint => DateTime.UtcNow)
                .SetProperty(endpoint => endpoint.FailureCount, 0)
                .SetProperty(endpoint => endpoint.LastErrorCode, string.Empty)
                .SetProperty(endpoint => endpoint.UpdatedAt, endpoint => DateTime.UtcNow), cancellationToken);
        }
        else if (receipt.Outcome is ReminderDeliveryOutcome.PermanentFailure or ReminderDeliveryOutcome.TransientFailure or ReminderDeliveryOutcome.Rejected)
        {
            var permanent = receipt.Outcome == ReminderDeliveryOutcome.PermanentFailure;
            var errorCode = Bounded(receipt.ErrorCode, 120);
            changed = await endpoints.ExecuteUpdateAsync(setters => setters
                .SetProperty(endpoint => endpoint.LastFailureAt, endpoint => DateTime.UtcNow)
                .SetProperty(endpoint => endpoint.FailureCount, endpoint => endpoint.FailureCount + 1)
                .SetProperty(endpoint => endpoint.LastErrorCode, errorCode)
                .SetProperty(endpoint => endpoint.Status, endpoint => permanent ? "disabled" : endpoint.Status)
                .SetProperty(endpoint => endpoint.UpdatedAt, endpoint => DateTime.UtcNow), cancellationToken);
        }
        else
        {
            // Pin a still-current endpoint through the receipt insert, without changing it.
            changed = await endpoints.ExecuteUpdateAsync(setters => setters
                .SetProperty(endpoint => endpoint.FailureCount, endpoint => endpoint.FailureCount), cancellationToken);
        }

        if (changed == 0 && receipt.DeviceId != null &&
            receipt.Outcome is ReminderDeliveryOutcome.Delivered or ReminderDeliveryOutcome.Rejected or ReminderDeliveryOutcome.Expired)
        {
            // A rotation during dispatch must not transfer delivery statistics to the new token.
            // Pin the unchanged device identity for deduplication without mutating its registration.
            changed = await device.ExecuteUpdateAsync(setters => setters
                .SetProperty(endpoint => endpoint.FailureCount, endpoint => endpoint.FailureCount), cancellationToken);
        }
        return changed == 1 ? endpointId : null;
    }

    private static IQueryable<TaskReminderJobEntity> Eligible(KanbanDbContext db, DateTime now, DateTime freshnessCutoff) =>
        db.TaskReminderJobs.Where(job => job.Workspace != null && job.Workspace.ArchivedAt == null &&
            job.NotifyAt > freshnessCutoff && job.NextAttemptAt <= now &&
            (job.Status == "scheduled" ||
             (job.Status == "processing" && job.LockedUntil != null && job.LockedUntil <= DateTime.UtcNow)));

    private static IQueryable<TaskReminderJobEntity> Owned(KanbanDbContext db, long id, string token) =>
        db.TaskReminderJobs.Where(job => job.Id == id && job.Status == "processing" &&
            job.LockedBy == token && job.LockedUntil > DateTime.UtcNow);

    private static IQueryable<TaskReminderJobEntity> Deliverable(IQueryable<TaskReminderJobEntity> query) =>
        query.Where(job => job.Workspace != null && job.Workspace.ArchivedAt == null &&
            job.Task != null && !job.Task.IsArchived && job.Task.ArchivedAt == null && job.Task.FinishedAt == null &&
            job.Task.Board != null && job.Task.Board.WorkspaceId == job.WorkspaceId && job.Task.Board.ArchivedAt == null);

    private async Task<KanbanDbContext> CreateAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static string OutcomeName(ReminderDeliveryOutcome outcome) => outcome switch
    {
        ReminderDeliveryOutcome.Delivered => "delivered",
        ReminderDeliveryOutcome.TransientFailure => "transient_failure",
        ReminderDeliveryOutcome.PermanentFailure => "permanent_failure",
        ReminderDeliveryOutcome.Rejected => "rejected",
        ReminderDeliveryOutcome.Expired => "expired",
        _ => "skipped"
    };

    private static string Bounded(string value, int length) => value.Length <= length ? value : value[..length];

    private static void ValidateLease(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 15);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, 600);
    }

    private static void ValidateToken(string token)
    {
        if (token.Length != 35 || !token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token[3..], "N", out _))
        {
            throw new ArgumentException("A versioned reminder attempt token is required.", nameof(token));
        }
    }
}
