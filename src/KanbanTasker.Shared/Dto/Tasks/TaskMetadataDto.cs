namespace KanbanTasker.Shared.Dto;

/// <summary>Complete editable task scalars. Child collections have their own read contracts.</summary>
public sealed record TaskMetadataDto
{
    public int Id { get; init; }
    public int BoardId { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public DateTimeOffset? StartAt { get; init; }
    public DateTimeOffset? DueAt { get; init; }
    public DateTimeOffset? EndAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public DateTimeOffset? ArchivedAt { get; init; }
    public int ReminderOffsetMinutes { get; init; } = -1;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public long PositionKey { get; init; }
    public string ColorKey { get; init; } = string.Empty;
    public string Tags { get; init; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; init; }
    public bool IsArchived { get; init; }
    public bool IsTitleCollapsed { get; init; }
    public string RecurrenceKind { get; init; } = "None";
    public string RecurrenceBehavior { get; init; } = "RegenerateOnComplete";
    public int RecurrenceInterval { get; init; } = 1;
    public string RecurrenceTargetColumn { get; init; } = string.Empty;
    public int? RecurrenceSourceTaskId { get; init; }
}
