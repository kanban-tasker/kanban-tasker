using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IWorkspaceExportArtifactRepository
{
    Task<WorkspaceExportArtifactEntity?> RegisterAsync(Guid jobId, string attemptToken, CancellationToken cancellationToken);

    Task<bool> BeginCreationAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken);

    Task<bool> AcknowledgeCreationAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken);

    Task<bool> MarkUploadedAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken);

    Task<bool> PublishAsync(Guid artifactId, string attemptToken, WorkspaceExportArtifact artifact, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> FindCleanupDueAsync(int batchSize, CancellationToken cancellationToken);

    Task<WorkspaceExportArtifactEntity?> TryClaimCleanupAsync(Guid artifactId, int maximumAttempts, CancellationToken cancellationToken);

    Task<bool> CompleteCleanupAsync(Guid artifactId, string cleanupToken, bool storageMissing, CancellationToken cancellationToken);

    Task<bool> DeferCleanupAsync(Guid artifactId, string cleanupToken, WorkspaceExportFailure failure, CancellationToken cancellationToken);
}
