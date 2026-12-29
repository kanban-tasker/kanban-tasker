namespace KanbanTasker.Shared.Dto;

public sealed class MoveTaskResultDto
{
    public TaskDto Task { get; set; } = new();
    public IReadOnlyList<TaskOrderDto> AffectedTasks { get; set; } = [];
    public string ClientMoveId { get; set; } = string.Empty;
    /// <summary>The committed workspace revision for a guarded cloud move; local moves have no collection revision.</summary>
    public string? CollectionVersion { get; set; }
    /// <summary>Other destination ranks changed; retain the move overlay until bounded authorized reads reconcile it.</summary>
    public bool RequiresColumnRefresh { get; set; }
}
