using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Ai;

internal sealed class AiLegacyAccountingRecovery(IAiAccountingPersistence persistence, IDurableBillingUsageGate billingUsageGate)
{
    public async Task AdoptDueAsync(CancellationToken cancellationToken)
    {
        foreach (var candidate in await persistence.FindLegacyDueAsync(cancellationToken))
            await persistence.AdoptLegacyAsync(PrepareAdoption(candidate), cancellationToken);
    }

    public async Task<AiAccountingSnapshot> AdoptAsync(WorkspaceSession session, long exchangeId, CancellationToken cancellationToken)
    {
        var candidate = await persistence.ReadLegacyAsync(exchangeId, session.UserProfileId, session.WorkspaceId, cancellationToken);
        return await persistence.AdoptLegacyAsync(PrepareAdoption(candidate), cancellationToken);
    }

    private AiLegacyAccountingAdoption PrepareAdoption(AiLegacyAccountingCandidate candidate)
    {
        var status = "reconciliation_required";
        var failure = "legacy_ai_reservation_request_unavailable";
        var reservationJson = string.Empty;
        var commitJson = string.Empty;
        if (!string.IsNullOrWhiteSpace(candidate.Reservation.ReservationId))
        {
            var source = candidate.Reservation;
            var reservation = new BillingUsageReservation(source.ReservationId, candidate.AccountId.ToString(),
                source.MeterCode, source.FeatureKey, source.EstimatedQuantity, source.EstimatedInputTokens,
                source.PricingPolicyVersion, source.IsEnabled);
            reservationJson = AiAccountingRecoveryProcessor.Write(reservation, 4000);
            status = "release_pending";
            failure = "ai_execution_interrupted";
            if (candidate.Status is "response_persisted" or "commit_pending")
            {
                status = "reconciliation_required";
                failure = "legacy_ai_response_unavailable";
                if (candidate.Assistant is not null)
                {
                    try
                    {
                        var response = ToChatResponse(candidate.Assistant);
                        var charge = candidate.CalculatedQuantity is { } quantity
                            ? new AiUsageCharge(quantity, candidate.PricingPolicyVersion, candidate.UsageFallbackApplied,
                                response.Usage?.InputTokens, response.Usage?.CachedInputTokens,
                                response.Usage?.CacheWriteTokens, response.Usage?.OutputTokens)
                            : billingUsageGate.CalculateCharge(reservation, response.Usage);
                        commitJson = AiAccountingRecoveryProcessor.Write(billingUsageGate.PrepareCommit(reservation, response, charge), 16000);
                        status = "commit_pending";
                        failure = string.Empty;
                    }
                    catch (JsonException) { failure = "legacy_ai_response_invalid"; }
                    catch (InvalidDataException) { failure = "legacy_ai_response_invalid"; }
                }
            }
        }
        return new(candidate.ExchangeId, candidate.ConversationId, candidate.AccountId, candidate.WorkspaceId,
            status, failure, reservationJson, commitJson);
    }

    private static AiChatResponse ToChatResponse(AiAccountingAssistant assistant) => new(
        assistant.Content,
        assistant.Actions.Select(action =>
        {
            using var document = JsonDocument.Parse(action.ArgumentsJson);
            return new AiPendingAction(action.Name, action.Description, document.RootElement.Clone());
        }).ToList(),
        [],
        new AiUsageMetadata(assistant.InputTokens, assistant.OutputTokens, assistant.TotalTokens,
            assistant.Model, assistant.CachedInputTokens, assistant.CacheWriteTokens));
}
