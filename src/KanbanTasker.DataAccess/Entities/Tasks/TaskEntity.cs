namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskEntity
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? StartAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? EndAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public int ReminderOffsetMinutes { get; set; } = -1;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public long PositionKey { get; set; }
    public string ColorKey { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    public bool IsTitleCollapsed { get; set; }
    public string RecurrenceKind { get; set; } = "None";
    public string RecurrenceBehavior { get; set; } = "RegenerateOnComplete";
    public int RecurrenceInterval { get; set; } = 1;
    public string RecurrenceTargetColumn { get; set; } = string.Empty;
    public int? RecurrenceSourceTaskId { get; set; }

    public BoardEntity? Board { get; set; }
    public ICollection<TaskAttachmentEntity> Attachments { get; set; } = [];
    public ICollection<TaskStepEntity> Steps { get; set; } = [];
    public ICollection<TaskActivityEntryEntity> ActivityEntries { get; set; } = [];
    public ICollection<TaskNoteVersionEntity> NoteVersions { get; set; } = [];
    public ICollection<TaskDependencyEntity> BlockingDependencies { get; set; } = [];
    public ICollection<TaskDependencyEntity> BlockedByDependencies { get; set; } = [];
    public ICollection<TaskReminderJobEntity> ReminderJobs { get; set; } = [];
}
