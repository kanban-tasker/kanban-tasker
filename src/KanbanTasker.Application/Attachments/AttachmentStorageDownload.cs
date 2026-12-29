namespace KanbanTasker.Application.Attachments;

public sealed record AttachmentStorageDownload(
    Stream Content,
    string ContentType,
    long SizeBytes);
