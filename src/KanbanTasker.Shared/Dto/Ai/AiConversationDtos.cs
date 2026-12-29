using System.Text.Json;

namespace KanbanTasker.Shared.Dto;

public class AiConversationSummaryDto
{
    public long Id { get; set; }
    public int WorkspaceId { get; set; }
    public int? BoardId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset LastMessageAt { get; set; }
}

public sealed class AiConversationDetailDto : AiConversationSummaryDto
{
    public List<AiConversationMessageDto> Messages { get; set; } = [];
}

public sealed record AiConversationContextDto(
    AiConversationSummaryDto Conversation,
    IReadOnlyList<AiConversationContextMessageDto> Messages,
    string HistoryPolicy);

public sealed class AiConversationMessageDto
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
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
    public List<AiConversationActionDto> Actions { get; set; } = [];
}

public sealed class AiConversationActionDto
{
    public long Id { get; set; }
    public long ConversationMessageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public JsonElement Arguments { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ResultContent { get; set; } = string.Empty;
    public bool? Success { get; set; }
    public bool IsAutoApplied { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExecutionStartedAt { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
}

public sealed class CreateAiConversationRequestDto
{
    public int? BoardId { get; set; }
    public string? Title { get; set; }
}

public sealed class SendAiConversationMessageRequestDto
{
    public string Content { get; set; } = string.Empty;
    public string ClientMessageId { get; set; } = string.Empty;
    public int? BoardId { get; set; }
    public IReadOnlyList<AiConversationContextMessageDto> ContextMessages { get; set; } = [];
}

public sealed class SendAiConversationMessageResponseDto
{
    public AiConversationDetailDto Conversation { get; set; } = new();
    public AiConversationMessageDto UserMessage { get; set; } = new();
    public AiConversationMessageDto AssistantMessage { get; set; } = new();
}

public sealed class ExecuteAiConversationActionResponseDto
{
    public AiConversationActionDto Action { get; set; } = new();
    public AiConversationActionResultDto Result { get; set; } = new();
}

public sealed class AiConversationContextMessageDto
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

public sealed class AiConversationActionResultDto
{
    public string Name { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string Content { get; set; } = string.Empty;
}
