using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Dto;

public sealed class TodayHomeListQuery
{
    public AgendaScope Scope { get; set; } = AgendaScope.Current;
    public int? WorkspaceId { get; set; }
    public DateTimeOffset? AsOf { get; set; }
    public string? TimeZoneId { get; set; }
    public string? CollectionVersion { get; set; }
    public int? AnchorItemId { get; set; }
    public int? BeforeItemId { get; set; }
}
