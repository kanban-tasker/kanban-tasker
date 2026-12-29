namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskNoteVersionEntity
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public string Content { get; set; } = string.Empty;
    public string DocumentPath { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public TaskEntity? Task { get; set; }
}
