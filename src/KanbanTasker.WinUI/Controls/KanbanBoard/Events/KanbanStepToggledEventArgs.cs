using System;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Models;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanStepToggledEventArgs(KanbanTaskCard card, KanbanStepPreview step, KanbanStepToggleRequest request) : EventArgs
{
    public KanbanTaskCard Card { get; } = card;

    public KanbanStepPreview Step { get; } = step;

    public KanbanStepToggleRequest Request { get; } = request;
}
