namespace KanbanTasker.Application.Workspaces;

public sealed class UnavailableWorkspaceExportArtifactStorage : IWorkspaceExportArtifactStorage
{
    public bool IsConfigured => false;

    public Task CreateAsync(string blobName, CancellationToken cancellationToken) => throw Unavailable();
    public Task AcquireAsync(string blobName, string leaseId, CancellationToken cancellationToken) => throw Unavailable();
    public Task RenewAsync(string blobName, string leaseId, CancellationToken cancellationToken) => throw Unavailable();
    public Task WriteAsync(string blobName, string leaseId, Stream content, CancellationToken cancellationToken) => throw Unavailable();
    public Task<WorkspaceExportArtifactDeleteResult> DeleteWithNewLeaseAsync(string blobName, CancellationToken cancellationToken) => throw Unavailable();

    private static WorkspaceException Unavailable() => new(WorkspaceException.ExportUnavailable, "Workspace export storage is unavailable.");
}
