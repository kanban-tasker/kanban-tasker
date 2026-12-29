namespace KanbanTasker.DataAccess.Entities;

public sealed class WorkspaceEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ArchivedAt { get; set; }
    public Guid? DeletionToken { get; set; }
    public DateTimeOffset? DeletionStartedAt { get; set; }

    public ICollection<WorkspaceMemberEntity> Members { get; set; } = [];
    public ICollection<BoardEntity> Boards { get; set; } = [];
    public ICollection<TaskListEntity> Lists { get; set; } = [];
}
