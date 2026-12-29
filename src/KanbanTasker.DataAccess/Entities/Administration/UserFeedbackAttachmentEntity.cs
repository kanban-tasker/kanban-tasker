namespace KanbanTasker.DataAccess.Entities;

public sealed class UserFeedbackAttachmentEntity
{
    public long Id { get; set; }
    public long FeedbackId { get; set; }
    public UserFeedbackEntity Feedback { get; set; } = null!;
    public Guid ClientAttachmentId { get; set; }
    public int DisplayOrder { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string BlobName { get; set; } = string.Empty;
    public string StagedBlobName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string UploadState { get; set; } = string.Empty;
    public DateTimeOffset UploadExpiresAt { get; set; }
    public DateTimeOffset RetentionExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? ExpiredAt { get; set; }
}
