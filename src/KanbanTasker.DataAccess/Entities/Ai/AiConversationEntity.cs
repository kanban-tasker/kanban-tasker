namespace KanbanTasker.DataAccess.Entities;

public sealed class AiConversationEntity
{
    public long Id { get; set; }
    public int WorkspaceId { get; set; }
    public int? UserProfileId { get; set; }
    public int? BoardId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastMessageAt { get; set; } = DateTimeOffset.UtcNow;

    public WorkspaceEntity? Workspace { get; set; }
    public UserProfileEntity? UserProfile { get; set; }
    public BoardEntity? Board { get; set; }
    public ICollection<AiConversationMessageEntity> Messages { get; set; } = [];
    public ICollection<AiConversationExchangeEntity> Exchanges { get; set; } = [];
}
