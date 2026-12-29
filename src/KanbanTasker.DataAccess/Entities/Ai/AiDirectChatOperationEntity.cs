namespace KanbanTasker.DataAccess.Entities;

/// <summary>Private replay receipt, not a conversation or a source of financial authority.</summary>
public sealed class AiDirectChatOperationEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public int WorkspaceId { get; set; }
    public string IdentityHash { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public string ProtectedResponse { get; set; } = string.Empty;
    public string Status { get; set; } = "processing";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResponseExpiresAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
