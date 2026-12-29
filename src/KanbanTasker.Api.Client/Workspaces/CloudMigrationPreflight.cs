using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

/// <summary>Client-side explanation only. The import endpoint remains quota authority.</summary>
public static class CloudMigrationPreflight
{
    public static string? GetBlockReason(LocalCloudMigrationAnalysis analysis, ClientBillingSnapshot snapshot,
        bool showHostedPlans = false)
    {
        if (!snapshot.IsCloudStatus || !snapshot.HasWorkspaceAccess ||
            snapshot.State is ClientBillingState.Loading or ClientBillingState.Unavailable or ClientBillingState.EnvironmentAccessDenied)
            return "Cloud access could not be verified. Refresh your account before moving local data.";
        // Billing can be disabled while the server still enforces explicit community limits.
        var open = snapshot.State == ClientBillingState.CloudOpen;
        if (snapshot.Entitlements is null && !open)
            return "Cloud limits could not be verified. Refresh your account before moving local data.";

        var limits = new (int Count, int? Limit, string Name)[]
        {
            (analysis.WorkspaceCount, snapshot.MaxWorkspaces, "workspaces"),
            (analysis.BoardCount, snapshot.MaxBoards, "boards"),
            (analysis.TaskCount, snapshot.MaxTasks, "tasks total"),
            (analysis.ListCount, snapshot.Entitlements?.GetNumber("max_lists"), "lists"),
            (analysis.ListItemCount, snapshot.Entitlements?.GetNumber("max_list_items"), "list items")
        };
        var reasons = limits.Where(item => item.Limit is { } limit && item.Count > limit)
            .Select(item => $"Your local data contains {item.Count:N0} {item.Name}. The limit is {item.Limit:N0}.")
            .ToList();
        if (analysis.AttachmentCount > 0 && snapshot.Entitlements?.GetBoolean("attachments.enabled", fallback: open) == false)
            reasons.Add("Your local data includes attachments. Uploads are unavailable for this account.");
        if (reasons.Count == 0) return null;
        var advice = showHostedPlans && !open
            ? "Choose a plan with sufficient capacity or stay local."
            : "Check the limits with your server administrator or stay local.";
        return string.Join(" ", reasons) + " " + advice;
    }
}
