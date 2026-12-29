namespace KanbanTasker.Presentation.Models.KanbanBoard;

public sealed class KanbanStepToggleRequest
{
    public int TaskId { get; init; }

    public int StepId { get; init; }

    public bool IsComplete { get; init; }
}
