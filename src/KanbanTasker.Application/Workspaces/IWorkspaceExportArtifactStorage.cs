namespace KanbanTasker.Application.Workspaces;

/// <summary>Attempt-specific storage writes; the durable artifact ledger owns recovery decisions.</summary>
public interface IWorkspaceExportArtifactStorage
{
    bool IsConfigured => true;

    long MaximumPackageBytes => WorkspaceLifecycleOptions.MaximumExportPackageBytes;

    Task CreateAsync(string blobName, CancellationToken cancellationToken);

    Task AcquireAsync(string blobName, string leaseId, CancellationToken cancellationToken);

    Task RenewAsync(string blobName, string leaseId, CancellationToken cancellationToken);

    Task WriteAsync(string blobName, string leaseId, Stream content, CancellationToken cancellationToken);

    Task<WorkspaceExportArtifactDeleteResult> DeleteWithNewLeaseAsync(string blobName, CancellationToken cancellationToken);
}

public enum WorkspaceExportArtifactDeleteResult
{
    Deleted,
    WriterStillOwnsLease,
    MissingRequiresCreationEvidence
}
