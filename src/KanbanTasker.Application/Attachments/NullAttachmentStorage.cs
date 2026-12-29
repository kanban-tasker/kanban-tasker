namespace KanbanTasker.Application.Attachments;

public sealed class NullAttachmentStorage : IAttachmentStorage
{
    public string ContainerName => string.Empty;

    public bool IsConfigured => false;

    public Task<AttachmentStorageLink> CreateUploadLinkAsync(
        string blobName,
        string contentType,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Attachment storage is not configured.");

    public Task<AttachmentStorageLink> CreateDownloadLinkAsync(
        string blobName,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Attachment storage is not configured.");

    public Task<AttachmentStorageProperties> GetPropertiesAsync(
        string blobName,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Attachment storage is not configured.");

    public Task<AttachmentStorageDownload> OpenReadAsync(
        string blobName,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Attachment storage is not configured.");

    public Task WriteAsync(
        string blobName,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Attachment storage is not configured.");

    public Task DeleteAsync(
        string blobName,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
