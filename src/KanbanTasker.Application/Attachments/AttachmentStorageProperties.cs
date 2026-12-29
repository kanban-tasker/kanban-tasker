namespace KanbanTasker.Application.Attachments;

public sealed record AttachmentStorageProperties(
    long SizeBytes,
    string ContentType,
    string ETag);
