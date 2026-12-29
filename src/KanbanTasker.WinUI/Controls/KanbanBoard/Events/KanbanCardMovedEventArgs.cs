using System;
using KanbanTasker.Presentation.Models.KanbanBoard;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanCardMovedEventArgs(KanbanCardMoveRequest request) : EventArgs
{
    public KanbanCardMoveRequest Request { get; } = request;
}
