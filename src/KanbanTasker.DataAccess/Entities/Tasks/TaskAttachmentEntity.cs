namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskAttachmentEntity
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int TaskId { get; set; }
    public int? UploadedByUserProfileId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string StorageProvider { get; set; } = "local";
    public string BlobContainer { get; set; } = string.Empty;
    public string BlobName { get; set; } = string.Empty;
    public string StoragePath { get; set; } = string.Empty;
    public string UploadStatus { get; set; } = "active";
    public string ClientUploadId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? UploadExpiresAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string StorageETag { get; set; } = string.Empty;
    public string UploadFailureReasonCode { get; set; } = string.Empty;
    public DateTimeOffset? DeletedAt { get; set; }

    public TaskEntity? Task { get; set; }
    public WorkspaceEntity? Workspace { get; set; }
    public UserProfileEntity? UploadedByUserProfile { get; set; }
}
