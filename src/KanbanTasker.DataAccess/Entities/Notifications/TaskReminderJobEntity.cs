namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskReminderJobEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public int WorkspaceId { get; set; }
    public int TaskId { get; set; }
    public DateTime NotifyAt { get; set; } = DateTime.UtcNow;
    public DateTime DueAt { get; set; } = DateTime.UtcNow;
    public int ReminderOffsetMinutes { get; set; }
    public string Status { get; set; } = "scheduled";
    public int AttemptCount { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public DateTime? LockedUntil { get; set; }
    public string LockedBy { get; set; } = string.Empty;
    public string LastErrorCode { get; set; } = string.Empty;
    public string LastErrorMessage { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeliveredAt { get; set; }
    public DateTime? CanceledAt { get; set; }

    public UserProfileEntity? UserProfile { get; set; }
    public WorkspaceEntity? Workspace { get; set; }
    public TaskEntity? Task { get; set; }
}
