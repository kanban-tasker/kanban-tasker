namespace KanbanTasker.DataAccess.Entities;

public sealed class AttachmentBlobDeletionJobEntity
{
    public int Id { get; set; }

    public int? AttachmentId { get; set; }

    public string BlobName { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public int AttemptCount { get; set; }

    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;

    public DateTime? LockedUntil { get; set; }

    public string LockedBy { get; set; } = string.Empty;

    public string LastErrorCode { get; set; } = string.Empty;

    public string LastErrorMessage { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }
}
