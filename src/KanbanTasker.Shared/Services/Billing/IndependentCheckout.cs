namespace KanbanTasker.Shared.Services;

// Eligibility is independent of feature access. The server rechecks the current
// account, provider and product before creating any checkout.
public static class IndependentCheckout
{
    public static bool IsFree(string? state, string? source, string? statusPlan, string? entitlementPlan) =>
        source is null or "free" && statusPlan is null or "free" && entitlementPlan is null or "free"
        && (state is "none" or "free" or "canceled" or "expired" or "required"
            || state == "active" && source == "free" && statusPlan == "free" && entitlementPlan == "free");
}
