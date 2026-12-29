using System.Text.Json;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

internal static class KanbanBillingCatalogValidator
{
    public const string IncompleteCode = "billing_catalog_incomplete";
    public const string IncompleteMessage = "Your subscription is active, but access could not be refreshed. Try again shortly.";

    private static readonly string[] UnlimitedLimitKeys =
    [
        "max_workspaces",
        "max_boards",
        "max_tasks",
        "max_lists",
        "max_list_items"
    ];

    public static bool IsPersonalPlanComplete(BillingPlan? plan, CatalogPolicy policy) =>
        plan is not null && IsPersonalFeaturesComplete(plan.EffectiveFeatures, policy);

    public static bool IsActivePersonalIncomplete(BillingEntitlements entitlements, CatalogPolicy policy) =>
        string.Equals(entitlements.PlanCode, policy.PaidPlanCode, StringComparison.OrdinalIgnoreCase) &&
        IsActiveSubscription(entitlements.SubscriptionStatus) &&
        !IsPersonalFeaturesComplete(entitlements.Features, policy);

    private static bool IsActiveSubscription(string? status) =>
        string.Equals(status, "active", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "trialing", StringComparison.OrdinalIgnoreCase);

    private static bool IsPersonalFeaturesComplete(IReadOnlyDictionary<string, object?> features, CatalogPolicy policy)
    {
        var attachmentStorageBytes = GetLong(features, "attachments.storage_bytes");

        if (!GetBoolean(features, "workspace_access") ||
            !GetBoolean(features, "ai_assistant") ||
            !GetBoolean(features, "integrations.microsoft_todo") ||
            !GetBoolean(features, "attachments.enabled") ||
            attachmentStorageBytes is null || attachmentStorageBytes.Value < policy.MinimumAttachmentBytes ||
            GetLong(features, "usage.ai_credits.monthly") != policy.MonthlyCredits)
        {
            return false;
        }

        return UnlimitedLimitKeys.All(key =>
            features.TryGetValue(key, out var value) && IsNull(value));
    }

    private static bool GetBoolean(IReadOnlyDictionary<string, object?> features, string key) =>
        features.TryGetValue(key, out var value) && value switch
        {
            true => true,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            _ => false
        };

    private static long? GetLong(IReadOnlyDictionary<string, object?> features, string key)
    {
        if (!features.TryGetValue(key, out var value))
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number => number,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt64(out var number) => number,
            _ => null
        };
    }

    private static bool IsNull(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null };
}
