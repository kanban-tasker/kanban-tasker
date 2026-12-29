namespace KanbanTasker.Application.Attachments;

public interface IAttachmentStorage
{
    string ContainerName { get; }

    bool IsConfigured => !string.IsNullOrWhiteSpace(ContainerName);

    Task<AttachmentStorageLink> CreateUploadLinkAsync(
        string blobName,
        string contentType,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);

    // Direct Azure implementations retain their existing SAS contract.
    Task<AttachmentStorageLink> CreateSizedUploadLinkAsync(
        string blobName, long sizeBytes, string contentType, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        CreateUploadLinkAsync(blobName, contentType, expiresAt, cancellationToken);

    Task<AttachmentStorageLink> CreateDownloadLinkAsync(
        string blobName,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);

    Task<AttachmentStorageProperties> GetPropertiesAsync(
        string blobName,
        CancellationToken cancellationToken = default);

    Task<AttachmentStorageDownload> OpenReadAsync(
        string blobName,
        CancellationToken cancellationToken = default);

    Task WriteAsync(
        string blobName,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string blobName,
        CancellationToken cancellationToken = default);
}
