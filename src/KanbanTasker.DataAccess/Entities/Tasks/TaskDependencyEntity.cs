namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskDependencyEntity
{
    public int Id { get; set; }
    public int BlockingTaskId { get; set; }
    public int BlockedTaskId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public TaskEntity? BlockingTask { get; set; }
    public TaskEntity? BlockedTask { get; set; }
}
