namespace KanbanTasker.Application.Billing;

public sealed class BillingFeatureGate(IBillingGateway billingGateway) : IBillingFeatureGate
{
    public async Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken, forceRefresh);
        RequireWorkspaceAccess(entitlements);
    }

    private void RequireWorkspaceAccess(BillingEntitlements entitlements)
    {
        if (!entitlements.GetBoolean("workspace_access"))
        {
            throw new BillingFeatureDeniedException(
                "workspace_access",
                billingGateway.UsesManagedCatalog
                    ? "Subscribe to use cloud workspace."
                    : "This account does not have workspace access on this server.",
                "required");
        }
    }

    public async Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled && billingGateway is not NullBillingGateway { HasCommunityPolicy: true })
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        if (!entitlements.GetBoolean("ai_assistant"))
        {
            throw new BillingFeatureDeniedException(
                "ai_assistant",
                billingGateway.IsEnabled ? "AI Assistant is not included in the current plan." : "Kora is disabled on this server.",
                "limited");
        }
    }

    public async Task EnsureBoardCreationAllowedAsync(
        string accountId,
        int currentBoardCount,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        var maxBoards = entitlements.GetNumber("max_boards");
        if (maxBoards is not null && currentBoardCount >= maxBoards.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_boards",
                $"You have reached your board limit. Your current plan allows up to {FormatLimit(maxBoards.Value, "board")}.",
                "limited");
        }
    }

    public async Task EnsureWorkspaceCreationAllowedAsync(
        string accountId,
        int currentWorkspaceCount,
        CancellationToken cancellationToken = default)
    {
        var policy = await GetWorkspaceCreationPolicyAsync(accountId, cancellationToken);
        policy.EnsureCreationAllowed(currentWorkspaceCount);
    }

    public async Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled && billingGateway is not NullBillingGateway { HasCommunityPolicy: true })
        {
            return WorkspaceCreationPolicy.Unlimited;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        RequireWorkspaceAccess(entitlements);
        return new WorkspaceCreationPolicy(entitlements.GetNumber("max_workspaces")) { ServerLimit = !billingGateway.IsEnabled };
    }

    public async Task EnsureTaskCreationAllowedAsync(
        string accountId,
        int currentTaskCount,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        var maxTasks = entitlements.GetLong("max_tasks");
        if (maxTasks is not null && currentTaskCount >= maxTasks.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_tasks",
                $"You have reached your task limit. Your current plan allows up to {FormatLimit(maxTasks.Value, "task")}.",
                "limited");
        }
    }

    public async Task EnsureListCreationAllowedAsync(
        string accountId,
        int currentListCount,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        var maxLists = entitlements.GetNumber("max_lists");
        if (maxLists is not null && currentListCount >= maxLists.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_lists",
                billingGateway.UsesManagedCatalog
                    ? $"Free Cloud includes up to {FormatLimit(maxLists.Value, "list")}. Subscribe to the Personal plan for unlimited lists."
                    : $"Your current plan allows up to {FormatLimit(maxLists.Value, "list")}.",
                "limited");
        }
    }

    public async Task EnsureListItemCreationAllowedAsync(
        string accountId,
        int currentListItemCount,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        var maxListItems = entitlements.GetLong("max_list_items");
        if (maxListItems is not null && currentListItemCount >= maxListItems.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_list_items",
                billingGateway.UsesManagedCatalog
                    ? $"Free Cloud includes up to {FormatLimit(maxListItems.Value, "list item")}. Subscribe to the Personal plan for unlimited list items."
                    : $"Your current plan allows up to {FormatLimit(maxListItems.Value, "list item")}.",
                "limited");
        }
    }

    public async Task EnsureMicrosoftTodoAllowedAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled)
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        if (!entitlements.GetBoolean("integrations.microsoft_todo"))
        {
            throw new BillingFeatureDeniedException(
                "integrations.microsoft_todo",
                billingGateway.UsesManagedCatalog
                    ? "Microsoft To Do integration is included with the Personal plan."
                    : "Microsoft To Do integration is unavailable on this server plan.",
                "limited");
        }
    }

    public async Task EnsureWorkspaceImportAllowedAsync(
        string accountId,
        int currentWorkspaceCount,
        int currentBoardCount,
        int currentTaskCount,
        int currentListCount,
        int currentListItemCount,
        int incomingWorkspaceCount,
        int incomingBoardCount,
        int incomingTaskCount,
        int incomingListCount,
        int incomingListItemCount,
        int incomingAttachmentCount,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled && billingGateway is not NullBillingGateway { HasCommunityPolicy: true })
        {
            return;
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        RequireWorkspaceAccess(entitlements);
        var maxWorkspaces = entitlements.GetNumber("max_workspaces");
        if (incomingWorkspaceCount > 0 && maxWorkspaces is not null && (long)currentWorkspaceCount + incomingWorkspaceCount > maxWorkspaces.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_workspaces",
                billingGateway.IsEnabled
                    ? $"This import would exceed your workspace limit. Your current plan allows up to {FormatLimit(maxWorkspaces.Value, "workspace")}.{ImportAdvice}"
                    : $"This import would exceed the server limit of {FormatLimit(maxWorkspaces.Value, "workspace")} per account.",
                "limited");
        }

        var maxBoards = entitlements.GetNumber("max_boards");
        if (incomingBoardCount > 0 && maxBoards is not null && (long)currentBoardCount + incomingBoardCount > maxBoards.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_boards",
                $"This import would exceed your board limit. Your current plan allows up to {FormatLimit(maxBoards.Value, "board")}.{ImportAdvice}",
                "limited");
        }

        var maxTasks = entitlements.GetLong("max_tasks");
        if (incomingTaskCount > 0 && maxTasks is not null && (long)currentTaskCount + incomingTaskCount > maxTasks.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_tasks",
                $"This import would exceed your task limit. Your current plan allows up to {FormatLimit(maxTasks.Value, "task")}.{ImportAdvice}",
                "limited");
        }

        var maxLists = entitlements.GetNumber("max_lists");
        if (incomingListCount > 0 && maxLists is not null && (long)currentListCount + incomingListCount > maxLists.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_lists",
                $"This import would exceed your list limit. Your current plan allows up to {FormatLimit(maxLists.Value, "list")}.{ImportAdvice}",
                "limited");
        }

        var maxListItems = entitlements.GetLong("max_list_items");
        if (incomingListItemCount > 0 && maxListItems is not null && (long)currentListItemCount + incomingListItemCount > maxListItems.Value)
        {
            throw new BillingFeatureDeniedException(
                "max_list_items",
                $"This import would exceed your list item limit. Your current plan allows up to {FormatLimit(maxListItems.Value, "list item")}.{ImportAdvice}",
                "limited");
        }

        if (incomingAttachmentCount > 0 && !entitlements.GetBoolean("attachments.enabled"))
        {
            throw new BillingFeatureDeniedException(
                "attachments.enabled",
                billingGateway.UsesManagedCatalog
                    ? "Attachments are included with the Personal plan." + ImportAdvice
                    : "This server does not allow attachments for this account.",
                "limited");
        }
    }

    public async Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        if (!billingGateway.IsEnabled && billingGateway is not NullBillingGateway { HasCommunityPolicy: true })
        {
            return new AttachmentStoragePolicy(true, null, false);
        }

        var entitlements = await GetEntitlementsOrUnavailableAsync(accountId, cancellationToken);
        return new AttachmentStoragePolicy(
            entitlements.GetBoolean("attachments.enabled"),
            entitlements.GetLong("attachments.storage_bytes"),
            billingGateway.IsEnabled);
    }

    private async Task<BillingEntitlements> GetEntitlementsOrUnavailableAsync(
        string accountId,
        CancellationToken cancellationToken,
        bool forceRefresh = false)
    {
        try
        {
            return forceRefresh
                ? await billingGateway.GetEntitlementsAsync(accountId, true, cancellationToken)
                : await billingGateway.GetEntitlementsAsync(accountId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new BillingFeatureDeniedException(
                "workspace_access",
                "Billing status is temporarily unavailable. Try again shortly.",
                "unavailable",
                exception);
        }
    }

    private string ImportAdvice => billingGateway.UsesManagedCatalog
        ? " Subscribe to the Personal plan to move this workspace to cloud, or stay local."
        : string.Empty;

    private static string FormatLimit(long value, string singularName)
        => value == 1
            ? $"1 {singularName}"
            : $"{value:N0} {singularName}s";
}
