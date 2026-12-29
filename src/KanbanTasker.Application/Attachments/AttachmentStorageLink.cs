namespace KanbanTasker.Application.Attachments;

public sealed record AttachmentStorageLink(
    Uri Uri,
    DateTimeOffset ExpiresAt,
    IReadOnlyDictionary<string, string> RequiredHeaders);
