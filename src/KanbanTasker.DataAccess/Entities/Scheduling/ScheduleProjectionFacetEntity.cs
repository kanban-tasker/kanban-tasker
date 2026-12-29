namespace KanbanTasker.DataAccess.Entities;

/// <summary>Replaceable, projection-owned filter discovery; never an authorization source.</summary>
public sealed class ScheduleProjectionFacetEntity
{
    public Guid ProjectionId { get; set; }
    public long Ordinal { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string NormalizedValue { get; set; } = string.Empty;
    public int Rank { get; set; }
    public int? BoardId { get; set; }
    public int? WorkspaceId { get; set; }
}
