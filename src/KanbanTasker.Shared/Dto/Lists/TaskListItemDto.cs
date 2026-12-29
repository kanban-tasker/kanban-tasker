namespace KanbanTasker.Shared.Dto;

public class TaskListItemDto
{
    public int Id { get; set; }
    public int ListId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; set; }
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
    public TaskListDto? List { get; set; }
}
