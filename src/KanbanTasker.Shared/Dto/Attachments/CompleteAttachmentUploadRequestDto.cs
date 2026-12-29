namespace KanbanTasker.Shared.Dto;

public sealed class CompleteAttachmentUploadRequestDto
{
    public string? Sha256 { get; set; }

    public string? ETag { get; set; }

    public long? SizeBytes { get; set; }
}
