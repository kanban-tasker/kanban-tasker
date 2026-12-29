namespace KanbanTasker.DataAccess.Entities;

public sealed class WorkspaceExportJobEntity
{
    public Guid Id { get; set; }
    public int? WorkspaceId { get; set; }
    public int RequestedByUserProfileId { get; set; }
    public string Status { get; set; } = "queued";
    public string BlobName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string LockedBy { get; set; } = string.Empty;
    public DateTimeOffset? LockedUntil { get; set; }
    public string LastErrorCode { get; set; } = string.Empty;
    public string LastErrorMessage { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    public WorkspaceEntity? Workspace { get; set; }
    public UserProfileEntity? RequestedByUserProfile { get; set; }
}
