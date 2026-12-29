namespace KanbanTasker.Shared.Dto;

/// <summary>A configured column or historical task-category group, with complete filtered task counts.</summary>
public sealed record BoardColumnSummaryDto(
    int Id,
    int BoardId,
    string Name,
    string GroupKey,
    int Position,
    int MaxTaskLimit,
    double Width,
    string ColorHex,
    bool IsArchive,
    bool IsCompleted,
    bool IsFuture,
    long TaskCount)
{
    public bool IsOrphan => Id == 0;
    public string? DefaultCategory { get; init; }
    /// <summary>The true first configured ID, which alone owns unmapped categories. Null for legacy groups.</summary>
    public int? FirstConfiguredColumnId { get; init; }
}
