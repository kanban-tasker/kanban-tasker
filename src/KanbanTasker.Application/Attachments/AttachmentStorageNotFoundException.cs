namespace KanbanTasker.Application.Attachments;

public sealed class AttachmentStorageNotFoundException(string blobName)
    : Exception($"Attachment blob '{blobName}' was not found.")
{
    public string BlobName { get; } = blobName;
}
