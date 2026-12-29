using System;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanEditColumnRequestedEventArgs(int columnId, string columnName) : EventArgs
{
    public int ColumnId { get; } = columnId;

    public string ColumnName { get; } = columnName;
}
