namespace KanbanTasker.DataAccess.Entities;

public sealed class ScheduleProjectionEntity
{
    public Guid Id { get; set; }
    public int UserProfileId { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public string SourceVersion { get; set; } = string.Empty;
    public string QueryJson { get; set; } = string.Empty;
    public string Status { get; set; } = "queued";
    // Older projections expanded timed overnight work to whole civil days.
    public const int CurrentWorkflowVersion = 7;
    public int WorkflowVersion { get; set; } = CurrentWorkflowVersion;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string LockedBy { get; set; } = string.Empty;
    public DateTime? LockedUntil { get; set; }
    public int AttemptCount { get; set; }
    public int LastTaskId { get; set; }
    public int ProcessedTaskCount { get; set; }
    public long ItemCount { get; set; }
    public long FacetCount { get; set; }
    public string ErrorCode { get; set; } = string.Empty;
}

public sealed class ScheduleProjectionOccurrenceEntity
{
    public Guid ProjectionId { get; set; }
    public long Ordinal { get; set; }
    public long StartsAtTicks { get; set; }
    public long EndsAtTicks { get; set; }
    public int PriorityRank { get; set; }
    public string WorkspaceName { get; set; } = string.Empty;
    public string BoardName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
}

public sealed class ScheduleProjectionBudgetEntity
{
    public string Name { get; set; } = "calendar";
    public int PendingCount { get; set; }
    public long OccurrenceCount { get; set; }
    public long FacetCount { get; set; }
}
