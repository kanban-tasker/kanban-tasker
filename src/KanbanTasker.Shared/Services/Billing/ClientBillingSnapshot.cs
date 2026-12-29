using System.Collections.Generic;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public sealed record ClientBillingSnapshot(
    ClientBillingState State,
    string Title,
    string Message,
    BillingStatusDto? Status,
    BillingEntitlementsDto? Entitlements,
    BillingUsageSummaryDto? Usage,
    BillingAiCreditsDto? AiCredits,
    AttachmentStorageUsageDto? StorageUsage,
    IReadOnlyList<BillingPlanOption> SubscriptionPlans,
    IReadOnlyList<BillingPlanOption> CreditPacks,
    bool IsCloudStatus,
    bool HasWorkspaceAccess,
    bool HasAiAssistant,
    int? MaxWorkspaces,
    int? MaxBoards,
    int? MaxTasks)
{
    // Populated only by the current independent server overview, never restored from display cache.
    public bool IndependentCheckoutConfigured { get; init; }
    public string? IndependentPlanName { get; init; }

    public static bool AllowsRemoteWorkspace(BillingOverviewDto overview)
    {
        var access = overview.Entitlements;
        if (access is null || overview.Status is null) return false;
        var disabled = string.Equals(overview.Status.SubscriptionStatus, "disabled", System.StringComparison.OrdinalIgnoreCase);
        if (overview.BillingEnabled is bool enabled && enabled == disabled) return false;
        // Only legacy Free responses can omit this key. Never override false or a malformed value.
        if (overview.BillingEnabled is null && !access.Features.ContainsKey("workspace_access")
            && string.Equals(access.PlanCode, "free", System.StringComparison.OrdinalIgnoreCase))
            return true;

        return access.GetBoolean("workspace_access", false);
    }

    public static ClientBillingSnapshot LocalOpen() =>
        new(
            ClientBillingState.LocalOpen,
            "Local/open mode",
            "Billing is not enforced in local mode. Local boards, lists, tasks, and local BYOK AI stay available.",
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            false,
            true,
            true,
            null,
            null,
            null);
}
