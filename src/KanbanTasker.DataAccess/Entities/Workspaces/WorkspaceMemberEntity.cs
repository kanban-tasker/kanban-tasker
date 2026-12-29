namespace KanbanTasker.DataAccess.Entities;

public sealed class WorkspaceMemberEntity
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int UserProfileId { get; set; }
    public string Role { get; set; } = "Owner";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public WorkspaceEntity? Workspace { get; set; }
    public UserProfileEntity? UserProfile { get; set; }
}
