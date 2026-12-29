namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskListItemEntity
{
    public int Id { get; set; }
    public int ListId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string RecurrenceKind { get; set; } = "None";
    public int RecurrenceInterval { get; set; } = 1;
    public int? RecurrenceSourceItemId { get; set; }

    public TaskListEntity? List { get; set; }
}
