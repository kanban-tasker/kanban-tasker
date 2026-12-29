using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAttachmentBlobDeletionRepository
{
    Task<IReadOnlyList<int>> FindDueAsync(int batchSize, CancellationToken cancellationToken);
    Task<AttachmentBlobDeletionJobEntity?> TryClaimAsync(int jobId, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> RenewAsync(int jobId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> CompleteAsync(int jobId, string attemptToken, CancellationToken cancellationToken);
    Task<bool> FailAsync(int jobId, string attemptToken, BlobDeletionFailure failure, CancellationToken cancellationToken);
}

public sealed record BlobDeletionFailure(int AttemptCount, bool IsTerminal, int RetrySeconds);
