namespace KanbanTasker.Shared.Dto;

/// <summary>A bounded collection read. Items are not implicitly complete editable entities.</summary>
public sealed record PageDto<T>(
    IReadOnlyList<T> Items,
    string? NextCursor,
    string CollectionVersion,
    long? TotalCount = null,
    PageCountsDto? Counts = null,
    ListItemPageCountsDto? ItemCounts = null,
    bool IsAnchoredWindow = false,
    Guid? ProjectionId = null,
    TaskStepPageCountsDto? StepCounts = null)
{
    public BoardColumnPageCountsDto? BoardColumnCounts { get; init; }
    public ListCardPageCountsDto? ListCardCounts { get; init; }
    public ListTagGroupPageCountsDto? ListTagGroupCounts { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; init; }
}

public sealed record ListTagGroupSummaryDto(string GroupHandle, bool IsUntagged, string DisplayValue, long ItemCount)
{
    /// <summary>Stable within the authorized query revision; not an access handle.</summary>
    public string? GroupKey { get; init; }
}

/// <summary>Distinct filtered items, item-to-tag memberships, and distinct groups are different counts.</summary>
public sealed record ListTagGroupPageCountsDto(long UniqueItemCount, long MembershipCount, long GroupCount);

/// <summary>Matched items across all authorized active lists, including cards not yet loaded.</summary>
public sealed record ListCardPageCountsDto(long MatchedItemCount);

/// <summary>Matched tasks across the entire authorized board, not only loaded columns.</summary>
public sealed record BoardColumnPageCountsDto(long MatchedTaskCount);

/// <summary>Whole authorized checklist completion count, fenced by the page revision and returned on first pages only.</summary>
public sealed record TaskStepPageCountsDto(long CompletedCount);

/// <summary>Counts across the complete authorized, filtered item result; due-today requires explicit UTC bounds.</summary>
public sealed record ListItemPageCountsDto(long OpenCount, long CompletedCount, long? DueTodayCount);

/// <summary>Unfiltered authorized discovery totals, returned on the first page only.</summary>
public sealed record PageCountsDto(long ActiveCount, long ArchivedCount);

public sealed record PagingCapabilitiesDto(
    int Version,
    int DefaultPageSize,
    int MaxPageSize,
    IReadOnlyList<string> Collections);

public sealed record BoardSummaryDto(
    int Id,
    int? WorkspaceId,
    string Name,
    string NotesPreview,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ArchivedAt,
    int TaskCount,
    BoardMetadataDto? Metadata = null)
{
    /// <summary>Complete configured-column count, independent of loaded headers. Null on older responses.</summary>
    public int? ColumnCount { get; init; }
}

public sealed record BoardMetadataDto(int Id, int? WorkspaceId, string Name, string Notes, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt);

public sealed record TaskListMetadataDto(int Id, int? WorkspaceId, string Name, string Notes, string ColorHex, string IconKey,
    int SortOrder, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt, DateTimeOffset? ArchivedAt);

public sealed record TaskListSummaryDto(
    int Id,
    int? WorkspaceId,
    string Name,
    string NotesPreview,
    string ColorHex,
    string IconKey,
    int SortOrder,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ArchivedAt,
    int ItemCount,
    int CompletedItemCount,
    TaskListMetadataDto? Metadata = null);

public sealed record TaskSummaryDto(
    int Id,
    int BoardId,
    string Title,
    string DescriptionPreview,
    string Category,
    long PositionKey,
    string ColorKey,
    string Tags,
    bool IsArchived,
    bool IsTitleCollapsed,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? StartAt,
    DateTimeOffset? DueAt,
    DateTimeOffset? EndAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? ArchivedAt,
    int StepCount,
    int CompletedStepCount,
    int AttachmentCount,
    int ReminderOffsetMinutes,
    string RecurrenceKind,
    string RecurrenceBehavior,
    int RecurrenceInterval,
    string RecurrenceTargetColumn,
    int? RecurrenceSourceTaskId,
    IReadOnlyList<TaskStepPreviewDto> StepPreview,
    TaskMetadataDto? Metadata = null)
{
    /// <summary>Client-local hydration of the page sidecar; not repeated on every wire row.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; set; }
}

public sealed record TaskStepPreviewDto(int Id, string Title, bool IsComplete, int Position);
