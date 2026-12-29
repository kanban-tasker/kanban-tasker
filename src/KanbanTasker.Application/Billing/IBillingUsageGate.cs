using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.Application.Billing;

public interface IBillingUsageGate
{
    Task<BillingUsageReservation> ReserveAiChatAsync(
        string accountId,
        AiChatRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<BillingUsageCommitResponse?> CommitAsync(
        BillingUsageReservation reservation,
        AiChatResponse response,
        AiUsageCharge charge,
        CancellationToken cancellationToken = default);

    AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage);

    Task ReleaseAsync(
        BillingUsageReservation reservation,
        string reason,
        CancellationToken cancellationToken = default);
}

public sealed record BillingUsageReservation(
    string ReservationId,
    string AccountId,
    string MeterCode,
    string FeatureKey,
    int EstimatedQuantity,
    int EstimatedInputTokens,
    string PricingPolicyVersion,
    bool IsEnabled);
