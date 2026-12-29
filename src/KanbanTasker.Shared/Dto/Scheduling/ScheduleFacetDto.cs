namespace KanbanTasker.Shared.Dto;

/// <summary>A filter choice from the complete immutable authorized schedule projection.</summary>
public sealed record ScheduleFacetDto(string Value, int? BoardId = null, int? WorkspaceId = null);
