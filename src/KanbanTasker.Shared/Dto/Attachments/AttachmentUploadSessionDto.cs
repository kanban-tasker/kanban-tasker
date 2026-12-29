namespace KanbanTasker.Shared.Dto;

public sealed class AttachmentUploadSessionDto
{
    public TaskAttachmentDto Attachment { get; set; } = new();

    public string UploadUrl { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public Dictionary<string, string> RequiredHeaders { get; set; } = [];

    public string TransferMode { get; set; } = "single";

    public long SingleUploadThresholdBytes { get; set; }

    public int BlockSizeBytes { get; set; }

    public int BlockUploadConcurrency { get; set; } = 2;

    public long MaxFileSizeBytes { get; set; }
}
