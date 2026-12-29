namespace KanbanTasker.Application.Kanban;

public sealed class KanbanOperationException(string code, string message) : Exception(message)
{
    public const string ColumnNotEmpty = "column_not_empty";
    public const string TaskBoardNotFound = "task_board_not_found";
    public const string TaskColumnNotFound = "task_column_not_found";
    public const string TaskStepOrderInvalid = "task_step_order_invalid";
    public const string TaskMoveConflict = "task_move_conflict";

    public string Code { get; } = code;
}
