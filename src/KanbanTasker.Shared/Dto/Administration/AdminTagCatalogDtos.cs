namespace KanbanTasker.Shared.Dto;

/// <summary>Operational progress only: no tag names, source text, or account identity.</summary>
public sealed record AdminTagCatalogStateDto(
    int WorkspaceId,
    string Status,
    int TaskCursor,
    int ItemCursor,
    bool TasksComplete,
    bool ItemsComplete,
    int WorkflowVersion,
    long InvalidationVersion,
    int FailureCount,
    string? FailureCode,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? LastProcessedAt);

public sealed class AdminTagCatalogFilter
{
    public string? Cursor { get; set; }
    public int PageSize { get; set; } = 25;
    public int? WorkspaceId { get; set; }
    public string? Status { get; set; }
    public bool AttentionOnly { get; set; } = true;
}
