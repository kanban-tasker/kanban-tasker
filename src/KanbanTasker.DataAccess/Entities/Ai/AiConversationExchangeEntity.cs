namespace KanbanTasker.DataAccess.Entities;

public sealed class AiConversationExchangeEntity
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public string ClientMessageId { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public int? BoardId { get; set; }
    public int Attempt { get; set; } = 1;
    public string Status { get; set; } = "processing";
    public string BillingReservationId { get; set; } = string.Empty;
    public string BillingMeterCode { get; set; } = string.Empty;
    public string BillingFeatureKey { get; set; } = string.Empty;
    public int EstimatedQuantity { get; set; }
    public int EstimatedInputTokens { get; set; }
    public int? CalculatedQuantity { get; set; }
    public string PricingPolicyVersion { get; set; } = string.Empty;
    public bool UsageFallbackApplied { get; set; }
    public bool BillingEnabled { get; set; }
    public long? UserMessageId { get; set; }
    public long? AssistantMessageId { get; set; }
    public string FailureCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public AiConversationEntity? Conversation { get; set; }
}
