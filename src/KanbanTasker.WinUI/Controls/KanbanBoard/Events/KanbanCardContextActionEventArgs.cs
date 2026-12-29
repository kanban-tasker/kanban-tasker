using System;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Models;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanCardContextActionEventArgs(
    KanbanTaskCard card,
    KanbanCardContextAction action,
    string? targetColumn = null,
    TaskListDto? targetList = null, int? sourceColumnId = null) : EventArgs
{
    public KanbanTaskCard Card { get; } = card;

    public KanbanCardContextAction Action { get; } = action;

    public string? TargetColumn { get; } = targetColumn;

    public TaskListDto? TargetList { get; } = targetList;
    public int? SourceColumnId { get; } = sourceColumnId;
}
