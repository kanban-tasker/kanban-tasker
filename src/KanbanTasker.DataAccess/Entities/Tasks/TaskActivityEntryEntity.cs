namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskActivityEntryEntity
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public string Body { get; set; } = string.Empty;
    public int? AuthorUserProfileId { get; set; }
    public string AuthorDisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public TaskEntity? Task { get; set; }
}
