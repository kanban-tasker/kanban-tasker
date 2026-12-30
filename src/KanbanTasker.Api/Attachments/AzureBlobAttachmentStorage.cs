using Azure;
using Azure.Identity;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using KanbanTasker.Application.Attachments;
using Microsoft.Extensions.Options;
using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Api.Attachments;

public sealed class AzureBlobAttachmentStorage(IOptions<AttachmentStorageOptions> options) : IAttachmentStorage
{
    private const string AttachmentCorsAllowedMethods = "PUT,GET,HEAD,OPTIONS";
    private const string AttachmentCorsAllowedHeaders = "content-type,x-ms-blob-type,x-ms-blob-content-type,x-ms-version,x-ms-client-request-id,x-ms-meta-*";
    private const string AttachmentCorsExposedHeaders = "etag,x-ms-request-id,x-ms-version,content-length,content-type";

    internal static void ApplyTransferLimits(AttachmentOptions options)
    {
        // Azure Block Blob supports 50,000 committed blocks. Respect the configured
        // client buffer size instead of growing allocations with an untrusted length.
        // https://learn.microsoft.com/azure/storage/blobs/scalability-targets
        const long maxBlocks = 50_000;
        const long maxPutBlobBytes = 5_000L * 1024 * 1024;
        var single = options.SingleUploadThresholdBytes > 0 ? options.SingleUploadThresholdBytes : 16L * 1024 * 1024;
        var block = options.BlockUploadBlockSizeBytes > 0 ? options.BlockUploadBlockSizeBytes : 8 * 1024 * 1024;
        options.SingleUploadThresholdBytes = Math.Min(single, maxPutBlobBytes);
        var transportLimit = Math.Max(options.SingleUploadThresholdBytes, maxBlocks * block);
        options.MaxFileSizeBytes = Math.Min(options.MaxFileSizeBytes, transportLimit);
    }

    private readonly Lazy<BlobStorageContext> storageContext = new(() => CreateStorageContext(options.Value));
    private readonly Lazy<BlobStorageContext> diagnosticContext = new(() => CreateStorageContext(
        options.Value, new BlobClientOptions { Retry = { MaxRetries = 0 } }));

    public string ContainerName => options.Value.Container;

    public IWorkspaceExportArtifactStorage CreateExportArtifactStorage() => new AzureAppendWorkspaceExportArtifactStorage(
        () => storageContext.Value.Container, () => IsConfigured, WorkspaceLifecycleOptions.MaximumExportPackageBytes);

    public async Task CheckContainerAsync(CancellationToken ct)
    {
        // This path intentionally never calls GetBlobClientAsync, which may create a container.
        _ = await diagnosticContext.Value.Container.GetPropertiesAsync(cancellationToken: ct);
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.Container) &&
        (!string.IsNullOrWhiteSpace(options.Value.ConnectionString) ||
            options.Value.UseManagedIdentity && !string.IsNullOrWhiteSpace(options.Value.AccountUrl));

    public async Task<AttachmentStorageLink> CreateUploadLinkAsync(
        string blobName,
        string contentType,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        var blob = await GetBlobClientAsync(blobName, cancellationToken);
        var uri = await CreateBlobSasUriAsync(
            blob,
            BlobSasPermissions.Create | BlobSasPermissions.Write,
            expiresAt,
            cancellationToken);

        return new AttachmentStorageLink(
            uri,
            expiresAt,
            new Dictionary<string, string>
            {
                ["x-ms-blob-type"] = "BlockBlob",
                ["Content-Type"] = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType
            });
    }

    public async Task<AttachmentStorageLink> CreateDownloadLinkAsync(
        string blobName,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        var blob = await GetBlobClientAsync(blobName, cancellationToken);
        var uri = await CreateBlobSasUriAsync(blob, BlobSasPermissions.Read, expiresAt, cancellationToken);
        return new AttachmentStorageLink(uri, expiresAt, new Dictionary<string, string>());
    }

    public async Task<AttachmentStorageProperties> GetPropertiesAsync(
        string blobName,
        CancellationToken cancellationToken = default)
    {
        var blob = storageContext.Value.Container.GetBlobClient(blobName);
        BlobProperties properties;
        try
        {
            properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new AttachmentStorageNotFoundException(blobName);
        }

        return new AttachmentStorageProperties(
            properties.ContentLength,
            properties.ContentType ?? "application/octet-stream",
            properties.ETag.ToString());
    }

    public async Task<AttachmentStorageDownload> OpenReadAsync(
        string blobName,
        CancellationToken cancellationToken = default)
    {
        var blob = storageContext.Value.Container.GetBlobClient(blobName);
        BlobProperties properties;
        try
        {
            properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new AttachmentStorageNotFoundException(blobName);
        }

        Stream content;
        try
        {
            content = await blob.OpenReadAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new AttachmentStorageNotFoundException(blobName);
        }

        return new AttachmentStorageDownload(
            content,
            properties.ContentType ?? "application/octet-stream",
            properties.ContentLength);
    }

    public async Task WriteAsync(
        string blobName,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var blob = await GetBlobClientAsync(blobName, cancellationToken);
        if (content.CanSeek)
        {
            content.Position = 0;
        }

        await blob.UploadAsync(
            content,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders
                {
                    ContentType = string.IsNullOrWhiteSpace(contentType)
                        ? "application/octet-stream"
                        : contentType
                }
            },
            cancellationToken);
    }

    public async Task DeleteAsync(
        string blobName,
        CancellationToken cancellationToken = default)
    {
        var blob = storageContext.Value.Container.GetBlobClient(blobName);
        await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
    }

    public async Task ConfigureCorsAsync(
        IReadOnlyCollection<string> allowedOrigins,
        int maxAgeSeconds,
        CancellationToken cancellationToken = default)
    {
        if (allowedOrigins.Count == 0)
        {
            return;
        }

        var service = storageContext.Value.Service;
        var properties = await service.GetPropertiesAsync(cancellationToken: cancellationToken);
        var rule = BuildAttachmentCorsRule(allowedOrigins, maxAgeSeconds);

        foreach (var existingRule in properties.Value.Cors.Where(IsManagedAttachmentCorsRule).ToList())
        {
            properties.Value.Cors.Remove(existingRule);
        }

        properties.Value.Cors.Add(rule);

        await service.SetPropertiesAsync(properties, cancellationToken: cancellationToken);
    }

    private static BlobCorsRule BuildAttachmentCorsRule(
        IReadOnlyCollection<string> allowedOrigins,
        int maxAgeSeconds) =>
        new()
        {
            AllowedOrigins = string.Join(",", allowedOrigins.Select(origin => origin.Trim()).Where(origin => origin.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)),
            AllowedMethods = AttachmentCorsAllowedMethods,
            AllowedHeaders = AttachmentCorsAllowedHeaders,
            ExposedHeaders = AttachmentCorsExposedHeaders,
            MaxAgeInSeconds = Math.Max(0, maxAgeSeconds)
        };

    private static bool IsManagedAttachmentCorsRule(BlobCorsRule rule) =>
        CorsValuesEqual(rule.AllowedMethods, AttachmentCorsAllowedMethods)
        && CorsValuesEqual(rule.AllowedHeaders, AttachmentCorsAllowedHeaders)
        && CorsValuesEqual(rule.ExposedHeaders, AttachmentCorsExposedHeaders);

    private static bool CorsValuesEqual(string? actual, string expected) =>
        SplitCorsValues(actual).SetEquals(SplitCorsValues(expected));

    private static HashSet<string> SplitCorsValues(string? values) =>
        (values ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<BlobClient> GetBlobClientAsync(string blobName, CancellationToken cancellationToken)
    {
        var container = storageContext.Value.Container;
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
        return container.GetBlobClient(blobName);
    }

    private async Task<Uri> CreateBlobSasUriAsync(
        BlobClient blob,
        BlobSasPermissions permissions,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        var configured = options.Value;
        var context = storageContext.Value;
        var builder = new BlobSasBuilder
        {
            BlobContainerName = context.Container.Name,
            BlobName = blob.Name,
            Resource = "b",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresOn = expiresAt
        };
        builder.SetPermissions(permissions);

        if (blob.CanGenerateSasUri)
        {
            return blob.GenerateSasUri(builder);
        }

        if (configured.UseManagedIdentity)
        {
            var key = await context.Service.GetUserDelegationKeyAsync(
                builder.StartsOn,
                builder.ExpiresOn,
                cancellationToken);
            var sas = builder.ToSasQueryParameters(key, context.AccountName);
            var uriBuilder = new BlobUriBuilder(blob.Uri)
            {
                Sas = sas
            };
            return uriBuilder.ToUri();
        }

        throw new InvalidOperationException("Attachment storage client cannot generate SAS URLs. Configure Attachments:ConnectionString or Attachments:UseManagedIdentity=true with AccountUrl.");
    }

    private static BlobStorageContext CreateStorageContext(AttachmentStorageOptions configured, BlobClientOptions? clientOptions = null)
    {
        if (!configured.Provider.Equals("AzureBlob", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsupported attachment storage provider '{configured.Provider}'.");
        }

        if (string.IsNullOrWhiteSpace(configured.Container))
        {
            throw new InvalidOperationException("Attachments:Container must be configured.");
        }

        if (!string.IsNullOrWhiteSpace(configured.ConnectionString))
        {
            var service = new BlobServiceClient(configured.ConnectionString, clientOptions);
            return new BlobStorageContext(
                service,
                service.GetBlobContainerClient(configured.Container),
                service.AccountName);
        }

        if (!string.IsNullOrWhiteSpace(configured.AccountUrl))
        {
            var service = new BlobServiceClient(new Uri(configured.AccountUrl), new DefaultAzureCredential(), clientOptions);
            return new BlobStorageContext(
                service,
                service.GetBlobContainerClient(configured.Container),
                service.AccountName);
        }

        throw new InvalidOperationException("Configure Attachments:ConnectionString for Azurite/local storage or Attachments:AccountUrl for Azure Blob Storage.");
    }

    private sealed record BlobStorageContext(
        BlobServiceClient Service,
        BlobContainerClient Container,
        string AccountName);
}
