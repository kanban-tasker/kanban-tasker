using System;

namespace KanbanTasker.WinUI.Controls.KanbanBoard.Events;

public sealed class KanbanAddTaskRequestedEventArgs(string columnName, bool createColumn = false) : EventArgs
{
    public string ColumnName { get; } = columnName;
    public bool CreateColumn { get; } = createColumn;
}
