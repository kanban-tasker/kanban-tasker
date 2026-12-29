namespace KanbanTasker.Shared.Dto;

/// <summary>Neighbors in the complete active list, excluding the moving item.</summary>
public sealed class MoveListItemRequestDto
{
    public int? BeforeItemId { get; set; }
    public int? AfterItemId { get; set; }
    /// <summary>Optional single step in the complete active order; -1 moves up and 1 down. Cannot accompany neighbors.</summary>
    public int? Direction { get; set; }
    public string CollectionVersion { get; set; } = string.Empty;
}
