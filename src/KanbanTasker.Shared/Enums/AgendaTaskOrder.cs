namespace KanbanTasker.Shared.Enums;

public enum AgendaTaskOrder
{
    Default,
    Widget,
    /// <summary>Due date, standard High/Medium/Low priority, workspace/board name, then real ID.</summary>
    DuePriority
}
