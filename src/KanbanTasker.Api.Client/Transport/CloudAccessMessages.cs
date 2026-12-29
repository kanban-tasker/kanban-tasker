namespace KanbanTasker.Api.Client;

public static class CloudAccessMessages
{
    public const string AttachmentStorageFull = "Attachment storage is full. Free up space before uploading another file.";
    public const string ServerAccessRestricted = "Your server restricts this action. Check your account access with the server administrator.";
    public const string HostedAccessEnded = "Cloud access has ended. Renew cloud access or move this device to local mode from Settings.";

    private static readonly string[] PurchasePrompts =
        ["Free Cloud", "Personal", "subscribe", "subscription", "upgrade", "buy ", "purchase", "checkout", "choose a plan", "view plans", "paid plan"];

    public static string ForServer(string? feature, string? code = null, string? billingState = null, string? detail = null)
    {
        if (billingState == "unavailable") return "Account access could not be verified. Try again shortly.";
        if (code == "attachments_not_included") feature = "attachments.enabled";
        if (code == "quota_exceeded") feature = "attachments.storage_bytes";

        // Keep the server's actual allowance and catalog name, never a guessed Free tier.
        // Older responses may embed a hosted subscription prompt in the detail itself.
        if ((feature?.StartsWith("max_", StringComparison.Ordinal) == true || feature == "attachments.storage_bytes")
            && detail is { Length: > 0 and <= 512 } && detail.Any(char.IsDigit) && !detail.Any(char.IsControl)
            && !PurchasePrompts.Any(prompt => detail.Contains(prompt, StringComparison.OrdinalIgnoreCase)))
            return detail.Trim();

        return feature switch
        {
            "max_workspaces" => "You have reached the workspace limit on this server.",
            "max_boards" => "You have reached the board limit on this server.",
            "max_tasks" => "You have reached the task limit on this server.",
            "max_lists" => "You have reached the list limit on this server.",
            "max_list_items" => "You have reached the list item limit on this server.",
            "attachments.enabled" => "Your server does not allow attachments for this account.",
            "attachments.storage_bytes" => AttachmentStorageFull,
            "ai_assistant" => "Your server does not allow AI assistance for this account.",
            "ai_credits" => "No AI credits are available for this account. Contact your server administrator.",
            "integrations.microsoft_todo" => "Your server restricts Microsoft To Do access for this account.",
            _ => ServerAccessRestricted
        };
    }

    internal static string ForHosted(string? feature, string? code, string? billingState, string detail)
    {
        var message = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        if (billingState == "unavailable") return message ?? "Billing status is temporarily unavailable. Try again shortly.";
        if (code == "attachments_not_included") feature = "attachments.enabled";
        // Some managed responses already include the complete next step.
        if (message?.Contains("Subscribe to the Personal plan", StringComparison.OrdinalIgnoreCase) == true)
            return message;
        return feature switch
        {
            "max_workspaces" => $"{message ?? "Free Cloud includes 1 workspace."} Subscribe to the Personal plan for higher limits.",
            "max_boards" => $"{message ?? "Free Cloud includes 3 boards."} Subscribe to the Personal plan for higher limits.",
            "max_tasks" => $"{message ?? "Free Cloud includes 75 tasks total across your account."} Subscribe to the Personal plan for higher limits.",
            "max_lists" => $"{message ?? "Free Cloud includes 3 lists."} Subscribe to the Personal plan for unlimited lists.",
            "max_list_items" => $"{message ?? "Free Cloud includes 30 list items."} Subscribe to the Personal plan for unlimited list items.",
            "attachments.enabled" => $"{message ?? "Attachments are not included on Free Cloud."} Subscribe to the Personal plan to upload files.",
            "attachments.storage_bytes" => $"{message ?? "Attachment storage is full."} Subscribe to the Personal plan or delete attachments to free storage.",
            "ai_assistant" or "ai_credits" => $"{message ?? "Kora AI is not included on Free Cloud."} Subscribe to the Personal plan to use AI.",
            "integrations.microsoft_todo" => message ?? "Microsoft To Do integration is included with the Personal plan.",
            _ => message ?? HostedAccessEnded
        };
    }
}
