namespace KanbanTasker.Shared.Dto;

public sealed class MoveTaskRequestDto
{
    public string Category { get; set; } = string.Empty;
    public int? BeforeTaskId { get; set; }
    public int? AfterTaskId { get; set; }
    public string ClientMoveId { get; set; } = string.Empty;
    /// <summary>Additive paged-board grouping; both this key and its collection revision are required together.</summary>
    public string? ColumnGroup { get; set; }
    public string? CollectionVersion { get; set; }
    /// <summary>Opt-in exact configured-column membership, including first-column orphan fallback. Mutually exclusive with ColumnGroup.</summary>
    public int? EffectiveColumnId { get; set; }
}
