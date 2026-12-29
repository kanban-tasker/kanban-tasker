namespace KanbanTasker.DataAccess.Entities;

public sealed class BoardEntity
{
    public int Id { get; set; }
    public int? WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? ArchivedAt { get; set; }

    public WorkspaceEntity? Workspace { get; set; }
    public ICollection<TaskEntity> Tasks { get; set; } = [];
}
