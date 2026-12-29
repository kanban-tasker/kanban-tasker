namespace KanbanTasker.Shared.Dto;

public sealed record AiConversationExchangeResultDto(
    AiConversationSummaryDto Conversation,
    AiConversationMessageDto UserMessage,
    AiConversationMessageDto AssistantMessage);

public sealed record AiConversationExchangeStatusDto(
    string State,
    string FailureCode,
    int? RetryAfterSeconds,
    AiConversationExchangeResultDto? Result);
