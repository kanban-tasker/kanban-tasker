namespace KanbanTasker.Shared.Dto;

public sealed class AttachmentDownloadLinkDto
{
    public string DownloadUrl { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }
}
