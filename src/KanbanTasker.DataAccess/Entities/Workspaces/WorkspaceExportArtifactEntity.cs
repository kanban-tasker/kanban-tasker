namespace KanbanTasker.DataAccess.Entities;

/// <summary>Independent recovery identity; deleting an account/job must not orphan its remote artifact.</summary>
public sealed class WorkspaceExportArtifactEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string AttemptToken { get; set; } = string.Empty;
    public string BlobName { get; set; } = string.Empty;
    public string WriterLeaseId { get; set; } = string.Empty;
    public int WorkflowVersion { get; set; } = 1;
    public string Stage { get; set; } = "create_pending";
    public bool CreationAcknowledged { get; set; }
    public DateTimeOffset Deadline { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public int CleanupAttemptCount { get; set; }
    public string LockedBy { get; set; } = string.Empty;
    public DateTimeOffset? LockedUntil { get; set; }
    public string LastErrorCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
