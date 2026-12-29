using System.Buffers;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Api.Attachments;

/// <summary>Export-only append storage. Appends cannot create a deleted blob or silently duplicate a block.</summary>
public sealed class AzureAppendWorkspaceExportArtifactStorage : IWorkspaceExportArtifactStorage
{
    private const int BlockBytes = 4 * 1024 * 1024;
    private readonly Lazy<BlobContainerClient> container;
    private readonly long maximumBytes;
    private readonly Func<bool> isConfigured;

    public bool IsConfigured => isConfigured();
    public long MaximumPackageBytes => maximumBytes;

    public AzureAppendWorkspaceExportArtifactStorage(BlobContainerClient container, long maximumBytes)
        : this(() => container, () => true, maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(container);
    }

    internal AzureAppendWorkspaceExportArtifactStorage(Func<BlobContainerClient> container, Func<bool> isConfigured, long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (maximumBytes is < 1 or > 50_000L * BlockBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumBytes), "Use an explicitly approved size within stable append-blob limits.");
        this.container = new(container);
        this.isConfigured = isConfigured;
        this.maximumBytes = maximumBytes;
    }

    public async Task CreateAsync(string blobName, CancellationToken cancellationToken)
    {
        await container.Value.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
        await GetBlob(blobName).CreateAsync(new AppendBlobCreateOptions
        {
            Conditions = new AppendBlobRequestConditions { IfNoneMatch = ETag.All },
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = "application/zip",
                ContentDisposition = "attachment; filename=\"kanban-workspace.zip\""
            }
        }, cancellationToken);
    }

    public async Task AcquireAsync(string blobName, string leaseId, CancellationToken cancellationToken)
    {
        ValidateLeaseId(leaseId);
        await GetBlob(blobName).GetBlobLeaseClient(leaseId).AcquireAsync(TimeSpan.FromSeconds(60), cancellationToken: cancellationToken);
    }

    public async Task RenewAsync(string blobName, string leaseId, CancellationToken cancellationToken)
    {
        ValidateLeaseId(leaseId);
        await GetBlob(blobName).GetBlobLeaseClient(leaseId).RenewAsync(cancellationToken: cancellationToken);
    }

    public async Task WriteAsync(string blobName, string leaseId, Stream content, CancellationToken cancellationToken)
    {
        ValidateLeaseId(leaseId);
        if (!content.CanRead || !content.CanSeek || content.Position != 0 || content.Length < 1 || content.Length > maximumBytes)
            throw new InvalidDataException("The export package must fit its approved size and start at byte zero.");
        var blob = GetBlob(blobName);
        var buffer = ArrayPool<byte>.Shared.Rent(BlockBytes);
        long offset = 0;
        try
        {
            while (offset < content.Length)
            {
                var length = (int)Math.Min(BlockBytes, content.Length - offset);
                await content.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken);
                using var block = new MemoryStream(buffer, 0, length, writable: false);
                await blob.AppendBlockAsync(block, new AppendBlobAppendBlockOptions
                {
                    Conditions = new AppendBlobRequestConditions
                    {
                        LeaseId = leaseId,
                        IfAppendPositionEqual = offset,
                        IfMaxSizeLessThanOrEqual = maximumBytes
                    }
                }, cancellationToken);
                offset += length;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public async Task<WorkspaceExportArtifactDeleteResult> DeleteWithNewLeaseAsync(string blobName, CancellationToken cancellationToken)
    {
        var blob = GetBlob(blobName);
        var leaseId = Guid.NewGuid().ToString("D");
        try
        {
            await blob.GetBlobLeaseClient(leaseId).AcquireAsync(TimeSpan.FromSeconds(60), cancellationToken: cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404 && exception.ErrorCode == "BlobNotFound")
        {
            return WorkspaceExportArtifactDeleteResult.MissingRequiresCreationEvidence;
        }
        catch (RequestFailedException exception) when (exception.Status == 409 && exception.ErrorCode == "LeaseAlreadyPresent")
        {
            return WorkspaceExportArtifactDeleteResult.WriterStillOwnsLease;
        }

        await blob.DeleteAsync(DeleteSnapshotsOption.IncludeSnapshots,
            new BlobRequestConditions { LeaseId = leaseId }, cancellationToken);
        return WorkspaceExportArtifactDeleteResult.Deleted;
    }

    private AppendBlobClient GetBlob(string blobName)
    {
        if (string.IsNullOrWhiteSpace(blobName) || blobName.Length > 1024
            || !blobName.StartsWith("workspace-exports/", StringComparison.Ordinal)
            || blobName.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("An attempt-specific export blob name is required.", nameof(blobName));
        return container.Value.GetAppendBlobClient(blobName);
    }

    private static void ValidateLeaseId(string leaseId)
    {
        if (!Guid.TryParseExact(leaseId, "D", out _))
            throw new ArgumentException("A fresh export storage lease ID is required.", nameof(leaseId));
    }
}
