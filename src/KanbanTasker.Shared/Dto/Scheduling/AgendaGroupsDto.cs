using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Dto;

/// <summary>Stable display inputs for complete My Plate metrics and incremental groups.</summary>
public sealed class AgendaGroupsQuery
{
    public AgendaScope Scope { get; set; } = AgendaScope.Current;
    public int? WorkspaceId { get; set; }
    public int? BoardId { get; set; }
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Query { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Priority { get; set; } = string.Empty;
    public bool IncludeArchived { get; set; }
    public string Grouping { get; set; } = "due";
    public string TimeZoneId { get; set; } = string.Empty;
    public DateTimeOffset? AsOf { get; set; }
    public string? CollectionVersion { get; set; }
    public AgendaGroupPolicy Policy { get; set; }
    public AgendaBoardLabelStyle BoardLabelStyle { get; set; }
    /// <summary>Inclusive authorized group seek under the matching collection version; retain on continuation.</summary>
    public string? AnchorGroupKey { get; set; }
    /// <summary>Exclusive group seek returning nearest predecessors in display order.</summary>
    public string? BeforeGroupKey { get; set; }
    /// <summary>Inclusive authorized task seek within the selected group and matching collection version.</summary>
    public int? AnchorTaskId { get; set; }
    /// <summary>Exclusive task seek returning nearest predecessors within the selected group.</summary>
    public int? BeforeTaskId { get; set; }
}

public sealed record AgendaGroupsSummaryDto(long TotalCount, long MatchingCount, long OpenCount,
    long OverdueCount, long HighCount, string CollectionVersion)
{
    public PersonalGroupingCountsDto? PersonalCounts { get; init; }
}

/// <summary>Membership includes overlaps; represented/unrepresented are distinct filtered tasks.</summary>
public sealed record PersonalGroupingCountsDto(long MembershipCount, long RepresentedTaskCount, long UnrepresentedTaskCount);

public sealed record AgendaGroupDto(string Key, string Title, long TotalCount, int? WorkspaceId = null, int? BoardId = null);

public sealed record AgendaGroupPreviewDto(string GroupKey, PageDto<AgendaTaskDto> Tasks);

public sealed record AgendaGroupsViewDto(AgendaGroupsSummaryDto Summary, PageDto<AgendaGroupDto> Groups,
    IReadOnlyList<AgendaGroupPreviewDto> Previews);
