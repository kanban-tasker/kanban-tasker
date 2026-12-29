namespace KanbanTasker.DataAccess.Entities;

public sealed class AiConversationMessageEntity
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int? InputTokens { get; set; }
    public int? CachedInputTokens { get; set; }
    public int? CacheWriteTokens { get; set; }
    public int? OutputTokens { get; set; }
    public int? TotalTokens { get; set; }
    public int? EstimatedCredits { get; set; }
    public int? ChargedCredits { get; set; }
    public string PricingPolicyVersion { get; set; } = string.Empty;
    public string BillingReservationId { get; set; } = string.Empty;
    public string BillingUsageEventId { get; set; } = string.Empty;
    public string ClientMessageId { get; set; } = string.Empty;

    public AiConversationEntity? Conversation { get; set; }
    public ICollection<AiConversationActionEntity> Actions { get; set; } = [];
}
