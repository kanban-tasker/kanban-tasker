using KanbanTasker.AI.Abstractions;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Billing;

public sealed class BillingUsageGate(
    IBillingGateway billingGateway,
    IAiUsageEstimator usageEstimator,
    IOptions<BillingUsageOptions> options,
    ILogger<BillingUsageGate> logger) : IDurableBillingUsageGate
{
    private readonly BillingUsageOptions _options = options.Value;

    public async Task<BillingUsageReservation> ReserveAiChatAsync(
        string accountId,
        AiChatRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
        => await ReservePreparedAsync(PrepareReservation(accountId, request, idempotencyKey), cancellationToken);

    public PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (!billingGateway.IsEnabled)
        {
            // Keep durable exchange identity and failure recovery, without
            // inventing a billable token budget for operator-funded Kora.
            return new(1, accountId, false, _options.AiChatPricingPolicyVersion,
                new BillingUsageReserveRequest(_options.MeterCode, _options.AiChatFeatureKey, 0, idempotencyKey));
        }
        var estimate = usageEstimator.Estimate(request);
        return new(1, accountId, billingGateway.IsEnabled, _options.AiChatPricingPolicyVersion,
            new BillingUsageReserveRequest(
                _options.MeterCode,
                _options.AiChatFeatureKey,
                estimate.Credits,
                idempotencyKey,
                estimate.EstimatedInputTokens,
                estimate.EstimatedOutputTokens,
                new Dictionary<string, object?>
                {
                    ["message_count"] = request.Messages.Count,
                    ["workspace_id"] = request.WorkspaceId,
                    ["board_id"] = request.BoardId,
                    ["base_credits"] = estimate.Breakdown.BaseCredits,
                    ["fresh_input_tokens"] = estimate.Breakdown.FreshInputTokens,
                    ["cached_input_tokens"] = estimate.Breakdown.CachedInputTokens,
                    ["cached_input_weight"] = estimate.Breakdown.CachedInputWeight,
                    ["output_token_weight"] = estimate.Breakdown.OutputTokenWeight,
                    ["weighted_tokens"] = estimate.Breakdown.WeightedTokens,
                    ["weighted_token_unit"] = estimate.Breakdown.WeightedTokenUnit,
                    ["variable_credits"] = estimate.Breakdown.VariableCredits
                }));
    }

    public async Task<BillingUsageReservation> ReservePreparedAsync(
        PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default)
    {
        if (prepared.Version != 1) throw new InvalidDataException("Unsupported prepared Billing reservation version.");
        var request = prepared.Request;
        if (!prepared.IsEnabled)
        {
            var identity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                prepared.AccountId + ":" + request.IdempotencyKey)));
            return new($"disabled:{identity}", prepared.AccountId, request.MeterCode, request.FeatureKey,
                0, request.EstimatedInputTokens ?? 0, prepared.PricingPolicyVersion, false);
        }

        RequireAccountingAvailable();
        var reservation = await billingGateway.ReserveUsageAsync(prepared.AccountId, request, cancellationToken);

        return new BillingUsageReservation(
            reservation.ReservationId,
            prepared.AccountId,
            reservation.MeterCode,
            reservation.FeatureKey,
            reservation.ReservedQuantity,
            request.EstimatedInputTokens ?? 0,
            prepared.PricingPolicyVersion,
            true);
    }

    public AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage) =>
        reservation.IsEnabled
            ? usageEstimator.CalculateActual(usage, reservation.EstimatedQuantity)
            : new AiUsageCharge(0, reservation.PricingPolicyVersion, false, null, null, null, null);

    public async Task<BillingUsageCommitResponse?> CommitAsync(
        BillingUsageReservation reservation,
        AiChatResponse response,
        AiUsageCharge charge,
        CancellationToken cancellationToken = default)
        => await CommitPreparedAsync(PrepareCommit(reservation, response, charge), cancellationToken);

    public PreparedAiUsageCommit PrepareCommit(
        BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge)
    {
        if (!reservation.IsEnabled)
        {
            return new(1, false, new BillingUsageCommitRequest(reservation.ReservationId,
                $"ai-chat-commit:{reservation.ReservationId}", 0), reservation.AccountId);
        }

        var chargingMode = _options.AiChatChargingMode.Trim().ToLowerInvariant();
        var committedQuantity = chargingMode is "actual"
            ? charge.Credits
            : reservation.EstimatedQuantity;
        if (charge.UsedFallback)
        {
            logger.LogWarning(
                "Kora usage accounting used the reserved ceiling. Policy={Policy}; Mode={Mode}; Reserved={Reserved}; HasInput={HasInput}; HasOutput={HasOutput}; HasCachedReads={HasCachedReads}; HasCacheWrites={HasCacheWrites}",
                charge.PricingPolicyVersion,
                chargingMode,
                reservation.EstimatedQuantity,
                charge.InputTokens.HasValue,
                charge.OutputTokens.HasValue,
                charge.CachedInputTokens.HasValue,
                charge.CacheWriteTokens.HasValue);
        }

        return new(1, reservation.IsEnabled,
            new BillingUsageCommitRequest(
                reservation.ReservationId,
                $"ai-chat-commit:{reservation.ReservationId}",
                committedQuantity,
                null,
                response.Usage?.Model,
                response.Usage?.InputTokens ?? reservation.EstimatedInputTokens,
                response.Usage?.OutputTokens ?? usageEstimator.EstimateResponseTokens(response),
                response.Usage?.CachedInputTokens,
                response.Usage?.CacheWriteTokens,
                charge.PricingPolicyVersion,
                new Dictionary<string, object?>
                {
                    ["assistant_message_length"] = response.AssistantMessage.Length,
                    ["pending_action_count"] = response.PendingActions.Count,
                    ["tool_result_count"] = response.ToolResults.Count,
                    ["model"] = response.Usage?.Model,
                    ["charging_mode"] = chargingMode,
                    ["calculated_credits"] = charge.Credits,
                    ["usage_fallback_applied"] = charge.UsedFallback
                }), reservation.AccountId);
    }

    public Task<BillingUsageCommitResponse?> CommitPreparedAsync(
        PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default)
    {
        if (prepared.Version != 1) throw new InvalidDataException("Unsupported prepared Billing commit version.");
        if (!prepared.IsEnabled) return Task.FromResult<BillingUsageCommitResponse?>(null);
        RequireAccountingAvailable();
        return SendCommitAsync(prepared, cancellationToken);
    }

    private async Task<BillingUsageCommitResponse?> SendCommitAsync(
        PreparedAiUsageCommit prepared, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(prepared.AccountId)
            ? await billingGateway.CommitUsageAsync(prepared.Request, cancellationToken)
            : await billingGateway.CommitUsageAsync(prepared.AccountId, prepared.Request, cancellationToken);

    public async Task ReleaseAsync(
        BillingUsageReservation reservation,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (!reservation.IsEnabled)
        {
            return;
        }

        RequireAccountingAvailable();
        await billingGateway.ReleaseUsageAsync(
            reservation.AccountId,
            new BillingUsageReleaseRequest(reservation.ReservationId, reason),
            cancellationToken);
    }

    private void RequireAccountingAvailable()
    {
        if (!billingGateway.IsEnabled) throw new BillingRecoveryUnavailableException();
    }
}
