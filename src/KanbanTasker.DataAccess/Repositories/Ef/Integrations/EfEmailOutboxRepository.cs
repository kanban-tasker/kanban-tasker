using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfEmailOutboxRepository(IDbContextFactory<KanbanDbContext> factory) : IEmailOutboxRepository
{
    public async Task<IReadOnlyList<long>> FindDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 250);
        await using var db = await CreateAsync(cancellationToken);
        return await Eligible(db).OrderBy(message => message.NextAttemptAt).ThenBy(message => message.Id)
            .Select(message => message.Id).Take(batchSize).ToListAsync(cancellationToken);
    }

    public async Task<TransactionalEmailOutboxMessageEntity?> TryClaimAsync(long messageId, int leaseSeconds,
        TimeSpan maximumRetryAge, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximumRetryAge, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumRetryAge, TimeSpan.FromDays(365));
        var attemptToken = "v1:" + Guid.NewGuid().ToString("N");
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var changed = await Eligible(db).Where(message => message.Id == messageId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.Status, "sending")
                .SetProperty(message => message.LockedBy, attemptToken)
                .SetProperty(message => message.LockedUntil, message => DateTime.UtcNow.AddSeconds(leaseSeconds))
                .SetProperty(message => message.UpdatedAt, now), cancellationToken);
        if (changed != 1) return null;

        var message = await Owned(db, messageId, attemptToken).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (message is null) return null;

        var databaseNow = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (message.CreatedAt > databaseNow - maximumRetryAge) return message;

        await ExpireOwnedAsync(db, messageId, attemptToken, databaseNow, cancellationToken);
        return null;
    }

    private static Task<int> ExpireOwnedAsync(KanbanDbContext db, long messageId, string attemptToken,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        Owned(db, messageId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(message => message.Status, "failed")
            .SetProperty(message => message.LockedBy, string.Empty)
            .SetProperty(message => message.LockedUntil, (DateTime?)null)
            .SetProperty(message => message.LastErrorCode, "delivery_window_expired")
            .SetProperty(message => message.LastErrorMessage, "Automatic email delivery window expired; operator review is required.")
            .SetProperty(message => message.FailedAt, now)
            .SetProperty(message => message.UpdatedAt, now), cancellationToken);

    public async Task<bool> RenewAsync(long messageId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateLease(leaseSeconds);
        await using var db = await CreateAsync(cancellationToken);
        return await Owned(db, messageId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(message => message.LockedUntil, message => DateTime.UtcNow.AddSeconds(leaseSeconds)), cancellationToken) == 1;
    }

    public async Task<bool> CompleteAsync(long messageId, string attemptToken, CancellationToken cancellationToken)
    {
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        return await Owned(db, messageId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(message => message.Status, "sent")
            .SetProperty(message => message.LockedBy, string.Empty)
            .SetProperty(message => message.LockedUntil, (DateTime?)null)
            .SetProperty(message => message.SentAt, now)
            .SetProperty(message => message.UpdatedAt, now), cancellationToken) == 1;
    }

    public async Task<bool> FailAsync(long messageId, string attemptToken, EmailOutboxFailure failure, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.AttemptCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(failure.RetrySeconds, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failure.RetrySeconds, 3600);
        await using var db = await CreateAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        return await Owned(db, messageId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(message => message.Status, failure.IsTerminal ? "failed" : "queued")
            .SetProperty(message => message.AttemptCount, failure.AttemptCount)
            .SetProperty(message => message.NextAttemptAt, message => failure.IsTerminal
                ? message.NextAttemptAt : DateTime.UtcNow.AddSeconds(failure.RetrySeconds))
            .SetProperty(message => message.LockedBy, string.Empty)
            .SetProperty(message => message.LockedUntil, (DateTime?)null)
            .SetProperty(message => message.LastErrorCode, failure.ErrorCode)
            .SetProperty(message => message.LastErrorMessage, failure.ErrorMessage)
            .SetProperty(message => message.FailedAt, failure.IsTerminal ? now : (DateTimeOffset?)null)
            .SetProperty(message => message.UpdatedAt, now), cancellationToken) == 1;
    }

    // UtcNow stays inside each translated expression: ownership uses database time
    // at the conditional statement, not a process clock or an earlier time query.
    private static IQueryable<TransactionalEmailOutboxMessageEntity> Eligible(KanbanDbContext db) =>
        db.TransactionalEmailOutboxMessages.Where(message =>
            (message.Status == "queued" && message.NextAttemptAt <= DateTime.UtcNow) ||
            (message.Status == "sending" && message.LockedUntil != null && message.LockedUntil <= DateTime.UtcNow));

    private static IQueryable<TransactionalEmailOutboxMessageEntity> Owned(KanbanDbContext db, long messageId, string attemptToken)
    {
        if (string.IsNullOrWhiteSpace(attemptToken) || attemptToken.Length != 35 || !attemptToken.StartsWith("v1:", StringComparison.Ordinal) ||
            !Guid.TryParseExact(attemptToken[3..], "N", out _))
        {
            throw new ArgumentException("A current email attempt token is required.", nameof(attemptToken));
        }

        return db.TransactionalEmailOutboxMessages.Where(message => message.Id == messageId &&
            message.Status == "sending" && message.LockedBy == attemptToken && message.LockedUntil > DateTime.UtcNow);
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
        ArgumentOutOfRangeException.ThrowIfGreaterThan(leaseSeconds, 300);
    }
}
