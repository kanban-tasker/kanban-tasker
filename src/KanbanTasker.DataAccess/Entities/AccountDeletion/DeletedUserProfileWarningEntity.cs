namespace KanbanTasker.DataAccess.Entities;

public sealed class DeletedUserProfileWarningEntity
{
    public int Id { get; set; }
    public int DeletedUserProfileId { get; set; }
    public DeletedUserProfileEntity? DeletedUserProfile { get; set; }
    public string Code { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
