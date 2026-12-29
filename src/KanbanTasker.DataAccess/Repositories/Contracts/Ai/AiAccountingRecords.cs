namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record AiAccountingAcceptance(int AccountId, int WorkspaceId, long ConversationId,
    string ClientMessageId, string RequestHash, int? BoardId, string AttemptToken, string ReservationRequestJson);

public sealed record AiAccountingAccepted(long ExchangeId, long? OperationId, bool Created);

public sealed record AiAccountingSnapshot(long Id, long? ExchangeId, long ConversationId,
    int UserProfileId, int WorkspaceId, string Status, string ReservationRequestJson,
    string ReservationJson, string CommitRequestJson);

public sealed record AiAccountingReservationWrite(string Json, string ReservationId, string MeterCode,
    string FeatureKey, int EstimatedQuantity, int EstimatedInputTokens, string PricingPolicyVersion, bool IsEnabled);

public sealed record AiAccountingReplyWrite(int AccountId, int WorkspaceId, string Content, string Title,
    int? BoardId, AiAccountingAssistant Assistant, int CalculatedQuantity, string PricingPolicyVersion,
    bool UsageFallbackApplied, string CommitRequestJson);

public sealed record AiAccountingAssistant(string Content, string Model, int? InputTokens,
    int? CachedInputTokens, int? CacheWriteTokens, int? OutputTokens, int? TotalTokens,
    int? EstimatedCredits, string BillingReservationId, IReadOnlyList<AiAccountingAction> Actions);

public sealed record AiAccountingAction(string Name, string Description, string ArgumentsJson);

public sealed record AiLegacyAccountingCandidate(long ExchangeId, long ConversationId, int AccountId,
    int WorkspaceId, string Status, AiAccountingReservationWrite Reservation, int? CalculatedQuantity,
    string PricingPolicyVersion, bool UsageFallbackApplied, AiAccountingAssistant? Assistant);

public sealed record AiLegacyAccountingAdoption(long ExchangeId, long ConversationId, int AccountId,
    int WorkspaceId, string Status, string FailureCode, string ReservationJson, string CommitRequestJson);

public sealed class AiAccountingOwnershipException() : Exception("The accounting attempt no longer owns its operation.");
