using System.Security.Cryptography;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Workspaces;

/// <summary>The caller maintains the enclosing export-job claim.</summary>
public sealed class WorkspaceExportArtifactPublisher(
    IWorkspaceExportArtifactRepository artifacts,
    IWorkspaceExportArtifactStorage storage)
{
    public bool IsConfigured => storage.IsConfigured;

    public async Task<bool> PublishAsync(Guid jobId, string attemptToken, Stream package, int retentionHours,
        CancellationToken cancellationToken)
    {
        if (!package.CanRead || !package.CanSeek || package.Length < 1)
            throw new ArgumentException("A complete seekable export package is required.", nameof(package));
        if (package.Length > storage.MaximumPackageBytes) throw new WorkspaceExportSizeLimitException();
        ArgumentOutOfRangeException.ThrowIfLessThan(retentionHours, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(retentionHours, 168);
        var artifact = await artifacts.RegisterAsync(jobId, attemptToken, cancellationToken);
        if (artifact is null) return false;
        // Do not replay a possibly accepted create/upload on a repeated in-process call.
        if (!await artifacts.BeginCreationAsync(artifact.Id, attemptToken, cancellationToken)) return false;

        package.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(package, cancellationToken)).ToLowerInvariant();
        package.Position = 0;
        await storage.CreateAsync(artifact.BlobName, cancellationToken);
        if (!await artifacts.AcknowledgeCreationAsync(artifact.Id, attemptToken, cancellationToken)) return false;
        await storage.AcquireAsync(artifact.BlobName, artifact.WriterLeaseId, cancellationToken);
        using var writing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = RenewAsync(artifact.BlobName, artifact.WriterLeaseId, writing, renewal.Token);
        try
        {
            await storage.WriteAsync(artifact.BlobName, artifact.WriterLeaseId, package, writing.Token);
            writing.Token.ThrowIfCancellationRequested();
            if (!await artifacts.MarkUploadedAsync(artifact.Id, attemptToken, writing.Token)) return false;
            return await artifacts.PublishAsync(artifact.Id, attemptToken,
                new WorkspaceExportArtifact(artifact.BlobName, package.Length, hash, retentionHours), writing.Token);
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task RenewAsync(string blobName, string leaseId, CancellationTokenSource writing, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
                await storage.RenewAsync(blobName, leaseId, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The accepted write completed or its enclosing owner stopped.
        }
        catch
        {
            // Never continue committing under a lease whose renewal outcome is unknown.
            await writing.CancelAsync();
        }
    }
}
