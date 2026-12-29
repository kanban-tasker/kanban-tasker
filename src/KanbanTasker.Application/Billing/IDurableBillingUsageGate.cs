using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.Application.Billing;

/// <summary>Separates request preparation from replay-safe external accounting.</summary>
public interface IDurableBillingUsageGate : IBillingUsageGate
{
    PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey);

    Task<BillingUsageReservation> ReservePreparedAsync(
        PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default);

    PreparedAiUsageCommit PrepareCommit(
        BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge);

    Task<BillingUsageCommitResponse?> CommitPreparedAsync(
        PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default);
}

public sealed record PreparedAiUsageReservation(
    int Version,
    string AccountId,
    bool IsEnabled,
    string PricingPolicyVersion,
    BillingUsageReserveRequest Request);

public sealed record PreparedAiUsageCommit(int Version, bool IsEnabled, BillingUsageCommitRequest Request, string? AccountId = null);

public sealed class BillingRecoveryUnavailableException()
    : InvalidOperationException("Billing must be enabled to reconcile an accepted accounting operation.");
