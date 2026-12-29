using KanbanTasker.Presentation.Models;

namespace KanbanTasker.Presentation.Models.KanbanBoard;

public sealed class KanbanBoardCard
{
    public required KanbanTaskCard Card { get; init; }
}
