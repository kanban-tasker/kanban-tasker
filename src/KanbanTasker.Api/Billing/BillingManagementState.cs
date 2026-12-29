using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

public static class BillingManagementState
{
    private static readonly HashSet<string> ManagedPaidStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "active",
        "trialing",
        "past_due",
        "unpaid",
        "paused"
    };

    internal static string IndependentPlanLabel(string? code) => string.IsNullOrWhiteSpace(code)
        ? "Subscription" : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(code.Replace('_', ' '));

    public static BillingStatus Apply(BillingStatus status, bool managed)
    {
        if (status.SubscriptionStatus == "disabled")
        {
            return status with
            {
                ManagementMode = "disabled",
                ManagementMessage = "Billing is disabled; local/open workspace access is available."
            };
        }

        if (string.Equals(status.AccessSource, "complimentary", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status.ManagementMode, "complimentary", StringComparison.OrdinalIgnoreCase))
        {
            return status with
            {
                Provider = null,
                ManagementMode = "complimentary",
                ManagementMessage = !managed ? "Complimentary access." : string.Equals(status.AccessGrantType, "store_review", StringComparison.OrdinalIgnoreCase)
                    ? "Personal plan — complimentary review access."
                    : "Personal plan — complimentary access."
            };
        }

        if (!IsManagedPaidStatus(status))
        {
            // A terminal subscription can retain historical provider metadata.
            // Do not erase pending cancellation or provider ownership on an unresolved account.
            if (!managed && status.SubscriptionStatus is not ("expired" or "canceled")
                && (status.CancelAtPeriodEnd || !string.IsNullOrEmpty(status.Provider)))
                return status with { ManagementMode = "unavailable", ManagementMessage = "Refresh to verify your subscription." };

            return status with
            {
                CurrentPeriodStart = null,
                CurrentPeriodEnd = null,
                CancelAtPeriodEnd = false,
                Provider = null,
                ManagementMode = "checkout",
                ManagementMessage = managed
                    ? "Upgrade to Personal for unlimited cloud workspaces, hosted AI, attachments, and Microsoft To Do import."
                    : "View available plans for this server."
            };
        }

        if (string.Equals(status.Provider, "apple", StringComparison.OrdinalIgnoreCase))
        {
            return status with
            {
                ManagementMode = "app_store",
                ManagementMessage = "This subscription is managed by the Apple App Store."
            };
        }

        if (string.Equals(status.Provider, "google_play", StringComparison.OrdinalIgnoreCase))
        {
            return status with
            {
                ManagementMode = "play_store",
                ManagementMessage = "This subscription is managed by Google Play."
            };
        }

        return status with
        {
            ManagementMode = "portal",
            ManagementMessage = status.Provider is "stripe" or "paypal"
                ? "This subscription is managed on web."
                : "This subscription is managed by its original provider."
        };
    }

    private static bool IsManagedPaidStatus(BillingStatus status) =>
        !string.IsNullOrWhiteSpace(status.Provider) &&
        !string.Equals(status.PlanCode, "free", StringComparison.OrdinalIgnoreCase) &&
        ManagedPaidStatuses.Contains(status.SubscriptionStatus);
}
