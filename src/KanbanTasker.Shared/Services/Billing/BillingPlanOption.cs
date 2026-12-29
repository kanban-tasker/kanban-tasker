using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public sealed record BillingPlanOption(
    BillingPlanDto Plan,
    string PlanCode,
    string DisplayName,
    string BillingInterval,
    string PriceText,
    string SummaryText,
    string ButtonText,
    bool IsSubscription,
    bool IsCreditPack,
    int TopUpCredits,
    bool CheckoutAvailable,
    string? CheckoutUnavailableReason = null);
