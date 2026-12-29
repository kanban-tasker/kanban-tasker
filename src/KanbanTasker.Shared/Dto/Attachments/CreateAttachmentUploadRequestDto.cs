namespace KanbanTasker.Shared.Dto;

public sealed class CreateAttachmentUploadRequestDto
{
    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public string? Sha256 { get; set; }

    public string? ClientUploadId { get; set; }
}
