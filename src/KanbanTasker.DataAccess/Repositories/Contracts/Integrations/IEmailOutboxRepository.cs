using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IEmailOutboxRepository
{
    Task<IReadOnlyList<long>> FindDueAsync(int batchSize, CancellationToken cancellationToken);

    Task<TransactionalEmailOutboxMessageEntity?> TryClaimAsync(long messageId, int leaseSeconds,
        TimeSpan maximumRetryAge, CancellationToken cancellationToken);

    Task<bool> RenewAsync(long messageId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken);

    Task<bool> CompleteAsync(long messageId, string attemptToken, CancellationToken cancellationToken);

    Task<bool> FailAsync(long messageId, string attemptToken, EmailOutboxFailure failure, CancellationToken cancellationToken);
}

public sealed record EmailOutboxFailure(int AttemptCount, bool IsTerminal, int RetrySeconds, string ErrorCode, string ErrorMessage);
