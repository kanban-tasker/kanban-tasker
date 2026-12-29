namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskStepEntity
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public bool IsComplete { get; set; }
    public int Position { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public TaskEntity? Task { get; set; }
}
