namespace KanbanTasker.Shared.Dto;

/// <summary>Operational progress only: no tag names, source text, or account identity.</summary>
public sealed record AdminListItemTagProjectionStateDto(
    int ListId,
    string Status,
    int ItemCursor,
    long CompletedVersion,
    int WorkflowVersion,
    long InvalidationVersion,
    int FailureCount,
    string? FailureCode,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? LastProcessedAt);

public sealed class AdminListItemTagProjectionFilter
{
    public string? Cursor { get; set; }
    public int PageSize { get; set; } = 25;
    public int? ListId { get; set; }
    public string? Status { get; set; }
    public bool AttentionOnly { get; set; } = true;
}
