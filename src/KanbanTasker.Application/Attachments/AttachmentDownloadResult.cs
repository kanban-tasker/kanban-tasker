namespace KanbanTasker.Application.Attachments;

public sealed record AttachmentDownloadResult(
    Stream Content,
    string FileName,
    string ContentType,
    long SizeBytes);
