namespace KanbanTasker.Shared.Dto;

/// <summary>Bounded read-only dashboard cards; use detail routes before editing.</summary>
public sealed record TodaySummaryDto(
    IReadOnlyList<AgendaTaskDto> Upcoming,
    IReadOnlyList<AgendaTaskDto> HighPriority,
    IReadOnlyList<AgendaListItemDto> ListItemsDueToday,
    long DueTodayCount,
    long OverdueCount,
    string CollectionVersion)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TodayTaskBootstrapDto? TaskBootstrap { get; init; }

    public TodayHomeCountsDto? HomeCounts { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TodayHomeBootstrapDto? HomeBootstrap { get; init; }
}

/// <summary>Both complete default-order task pages for the fixed-offset Today dashboard, or omitted.</summary>
public sealed record TodayTaskBootstrapDto(PageDto<AgendaTaskDto> DueToday, PageDto<AgendaTaskDto> Overdue);

/// <summary>All five complete, unanchored Home pages, or omitted. At most 50 rows including overlaps.</summary>
public sealed record TodayHomeBootstrapDto(PageDto<AgendaTaskDto> DueToday, PageDto<AgendaTaskDto> Attention,
    PageDto<AgendaTaskDto> Upcoming, PageDto<AgendaTaskDto> HighPriority, PageDto<AgendaListItemDto> ListItems);

/// <summary>Full authorized counts; task sections overlap, so All must use the distinct union.</summary>
public sealed record TodayHomeCountsDto(long DueTodayCount, long AttentionCount, long UpcomingCount,
    long HighPriorityCount, long ListItemsDueTodayCount, long DistinctTaskUnionCount, long AllFocusCount);
