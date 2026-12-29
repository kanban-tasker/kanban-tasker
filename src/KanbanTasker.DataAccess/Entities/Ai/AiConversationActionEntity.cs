namespace KanbanTasker.DataAccess.Entities;

public sealed class AiConversationActionEntity
{
    public long Id { get; set; }
    public long ConversationMessageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ArgumentsJson { get; set; } = "{}";
    public string Status { get; set; } = "pending";
    public string ResultContent { get; set; } = string.Empty;
    public bool? Success { get; set; }
    public bool IsAutoApplied { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExecutionStartedAt { get; set; }
    public string ExecutionToken { get; set; } = string.Empty;
    public DateTimeOffset? AppliedAt { get; set; }

    public AiConversationMessageEntity? ConversationMessage { get; set; }
}
