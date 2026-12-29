namespace KanbanTasker.DataAccess.Entities;

public sealed class WorkerScheduleEntity
{
    public string Name { get; set; } = string.Empty;
    public int WorkflowVersion { get; set; } = 1;
    public string Status { get; set; } = "idle";
    public Guid OccurrenceId { get; set; }
    public Guid AttemptToken { get; set; }
    public DateTime LeaseExpiresAt { get; set; }
    public DateTime NextRunAt { get; set; }
    public DateTime? LastCompletedAt { get; set; }
}
