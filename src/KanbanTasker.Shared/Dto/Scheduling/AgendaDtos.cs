using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Dto;

public sealed class AgendaQuery
{
    public AgendaScope Scope { get; set; } = AgendaScope.Current;
    public int? WorkspaceId { get; set; }
    public int? BoardId { get; set; }
    /// <summary>Optional authorized task at the start of a paged task window; retain on continuation.</summary>
    public int? AnchorTaskId { get; set; }
    /// <summary>Exclusive authorized task whose nearest predecessors are returned in display order.</summary>
    public int? BeforeTaskId { get; set; }
    public DateTimeOffset? Date { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Query { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Priority { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string ColumnName { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Tag { get; set; } = string.Empty;
    public ScheduleDisplayMode DisplayMode { get; set; } = ScheduleDisplayMode.All;
    public bool IncludeArchived { get; set; }
    public bool ExcludeCompleted { get; set; }
    /// <summary>Allowlisted ordering for paged Today tasks; legacy agenda routes retain their ordering.</summary>
    public AgendaTaskOrder Order { get; set; }
    public AgendaTodayMode TodayMode { get; set; }
    /// <summary>Optional cohesive task projection; default preserves existing agenda semantics.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public AgendaTaskProfile Profile { get; set; }
    /// <summary>Stable Home or scheduled-widget owner instant; do not combine with legacy Date/From/To.</summary>
    public DateTimeOffset? AsOf { get; set; }
    public string? TimeZoneId { get; set; }
    public string? CollectionVersion { get; set; }
}

public sealed class AgendaTaskDto : TaskDto
{
    public int WorkspaceId { get; set; }
    public string WorkspaceName { get; set; } = string.Empty;
    public string BoardName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public int ChecklistCount { get; set; }
    public int CompletedChecklistCount { get; set; }
}

public sealed class AgendaListItemDto : TaskListItemDto
{
    public int WorkspaceId { get; set; }
    public string WorkspaceName { get; set; } = string.Empty;
    public string ListName { get; set; } = string.Empty;
}

public sealed class TodayAgendaDto
{
    public IReadOnlyList<AgendaTaskDto> DueToday { get; set; } = [];
    public IReadOnlyList<AgendaTaskDto> Overdue { get; set; } = [];
    public IReadOnlyList<AgendaTaskDto> Upcoming { get; set; } = [];
    public IReadOnlyList<AgendaTaskDto> HighPriority { get; set; } = [];
    public IReadOnlyList<AgendaListItemDto> ListItemsDueToday { get; set; } = [];
}

public sealed class CalendarAgendaDto
{
    public IReadOnlyList<AgendaTaskDto> Tasks { get; set; } = [];
}

public sealed class ScheduleAgendaDto
{
    public DateTimeOffset From { get; set; }
    public DateTimeOffset To { get; set; }
    public IReadOnlyList<ScheduleOccurrenceDto> Occurrences { get; set; } = [];
}

public sealed class ScheduleOccurrenceDto
{
    public string Id { get; set; } = string.Empty;
    public long ProjectionOrdinal { get; set; }

    // Calendar membership is half-open. A marker occupies one instant even though
    // its payload reserves a longer interval for drawing the card.
    public long CalendarEndUtcTicks() => Kind == ScheduleOccurrenceKind.WorkBlock ? EndsAt.UtcTicks : StartsAt.UtcTicks + 1;

    public bool IntersectsWindow(DateTimeOffset from, DateTimeOffset to) =>
        from < to && StartsAt < to && CalendarEndUtcTicks() > from.UtcTicks;

    public string SourceType { get; set; } = "Task";
    public int TaskId { get; set; }
    public int BoardId { get; set; }
    public int WorkspaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string DescriptionPreview { get; set; } = string.Empty;
    public string WorkspaceName { get; set; } = string.Empty;
    public string BoardName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; set; }
    public string Priority { get; set; } = string.Empty;
    public string ColorKey { get; set; } = string.Empty;
    public ScheduleOccurrenceKind Kind { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset? TaskStartAt { get; set; }
    public DateTimeOffset? TaskDueAt { get; set; }
    public DateTimeOffset? TaskEndAt { get; set; }
    public bool IsAllDay { get; set; }
    public bool IsCompleted { get; set; }
    public bool IsArchived { get; set; }
    public bool IsOverdue { get; set; }
    public bool IsRecurring { get; set; }
    public string RecurrenceKind { get; set; } = "None";
    public int RecurrenceInterval { get; set; } = 1;
    public int? SourceTaskId { get; set; }
}

public sealed class MyPlateAgendaDto
{
    public IReadOnlyList<AgendaTaskDto> Tasks { get; set; } = [];
    public IReadOnlyList<BoardDto> Boards { get; set; } = [];
}
