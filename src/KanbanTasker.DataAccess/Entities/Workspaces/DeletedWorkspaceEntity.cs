namespace KanbanTasker.DataAccess.Entities;

public sealed class DeletedWorkspaceEntity
{
    public long Id { get; set; }
    public int OriginalWorkspaceId { get; set; }
    public int? DeletedByUserProfileId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset DeletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int MemberCount { get; set; }
    public int BoardCount { get; set; }
    public int TaskCount { get; set; }
    public int ListCount { get; set; }
    public int ListItemCount { get; set; }
    public int AttachmentCount { get; set; }
    public long AttachmentBytes { get; set; }
    public int AiConversationCount { get; set; }
    public int ReminderCount { get; set; }
}
