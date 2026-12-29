namespace KanbanTasker.Presentation.Models.KanbanBoard;

public sealed class KanbanCardMoveRequest
{
    public int TaskId { get; init; }
    public int? SourceColumnId { get; init; }
    public int? TargetColumnId { get; init; }

    public string SourceColumn { get; init; } = string.Empty;

    public string TargetColumn { get; init; } = string.Empty;

    public int OldIndex { get; init; }

    public int NewIndex { get; init; }

    public int? BeforeTaskId { get; init; }

    public int? AfterTaskId { get; init; }
}
