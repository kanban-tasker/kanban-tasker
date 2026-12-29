using System;
using KanbanTasker.Presentation.Models.KanbanBoard;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanColumnCollapsedChangedEventArgs(KanbanBoardColumn column) : EventArgs
{
    public KanbanBoardColumn Column { get; } = column;
}
