namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskListEntity
{
    public int Id { get; set; }
    public int? WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#0C66E4";
    public string IconKey { get; set; } = "List";
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }

    public WorkspaceEntity? Workspace { get; set; }
    public ICollection<TaskListItemEntity> Items { get; set; } = [];
}
