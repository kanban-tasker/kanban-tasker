using System.Collections.Frozen;

namespace KanbanTasker.Application.DelegatedAccess;

public static class DelegatedScopes
{
    public const string Read = "kanban.read";
    public const string CreateTask = "kanban.tasks.create";
    public const string UpdateTask = "kanban.tasks.update";
    public const string MoveTask = "kanban.tasks.move";

    public static FrozenSet<string> All { get; } = new[]
    {
        Read,
        CreateTask,
        UpdateTask,
        MoveTask
    }.ToFrozenSet(StringComparer.Ordinal);
}
