using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IWorkspaceExportAttemptRepository
{
    Task<IReadOnlyList<Guid>> FindDueAsync(int batchSize, CancellationToken cancellationToken);
    Task<WorkspaceExportJobEntity?> TryClaimAsync(Guid id, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> RenewAsync(Guid id, string attemptToken, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> CompleteAsync(Guid id, string attemptToken, WorkspaceExportArtifact artifact, CancellationToken cancellationToken);
    Task<bool> FailAsync(Guid id, string attemptToken, WorkspaceExportFailure failure, CancellationToken cancellationToken);
}

public sealed record WorkspaceExportArtifact(string BlobName, long SizeBytes, string Sha256, int RetentionHours);

public sealed record WorkspaceExportFailure(int AttemptCount, bool IsTerminal, int RetrySeconds, string Code, string Message);
