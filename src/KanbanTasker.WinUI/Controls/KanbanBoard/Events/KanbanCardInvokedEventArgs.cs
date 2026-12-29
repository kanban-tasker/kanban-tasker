using System;
using KanbanTasker.Presentation.Models;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanCardInvokedEventArgs(KanbanTaskCard card) : EventArgs
{
    public KanbanTaskCard Card { get; } = card;
}
