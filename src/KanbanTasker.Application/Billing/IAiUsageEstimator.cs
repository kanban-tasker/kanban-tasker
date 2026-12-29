using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.Application.Billing;

public interface IAiUsageEstimator
{
    AiUsageEstimate Estimate(AiChatRequest request);

    AiUsageCharge CalculateActual(AiUsageMetadata? usage, int reservedQuantity);

    int EstimateResponseTokens(AiChatResponse response);
}

public sealed record AiUsageCharge(
    int Credits,
    string PricingPolicyVersion,
    bool UsedFallback,
    int? InputTokens,
    int? CachedInputTokens,
    int? CacheWriteTokens,
    int? OutputTokens);

public sealed record AiUsageEstimate(
    int Credits,
    int EstimatedInputTokens,
    int EstimatedOutputTokens,
    AiUsageEstimateBreakdown Breakdown);

public sealed record AiUsageEstimateBreakdown(
    int BaseCredits,
    int FreshInputTokens,
    int CachedInputTokens,
    int EstimatedOutputTokens,
    double CachedInputWeight,
    double OutputTokenWeight,
    int WeightedTokens,
    int WeightedTokenUnit,
    int VariableCredits);
