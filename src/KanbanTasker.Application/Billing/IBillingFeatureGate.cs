namespace KanbanTasker.Application.Billing;

public interface IBillingFeatureGate
{
    Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false);

    Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default);

    Task EnsureWorkspaceCreationAllowedAsync(
        string accountId,
        int currentWorkspaceCount,
        CancellationToken cancellationToken = default);

    Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(
        string accountId,
        CancellationToken cancellationToken = default);

    Task EnsureBoardCreationAllowedAsync(
        string accountId,
        int currentBoardCount,
        CancellationToken cancellationToken = default);

    Task EnsureTaskCreationAllowedAsync(
        string accountId,
        int currentTaskCount,
        CancellationToken cancellationToken = default);

    Task EnsureListCreationAllowedAsync(
        string accountId,
        int currentListCount,
        CancellationToken cancellationToken = default);

    Task EnsureListItemCreationAllowedAsync(
        string accountId,
        int currentListItemCount,
        CancellationToken cancellationToken = default);

    Task EnsureMicrosoftTodoAllowedAsync(
        string accountId,
        CancellationToken cancellationToken = default);

    Task EnsureWorkspaceImportAllowedAsync(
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
        CancellationToken cancellationToken = default);

    Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(
        string accountId,
        CancellationToken cancellationToken = default);
}

public sealed record AttachmentStoragePolicy(bool AttachmentsEnabled, long? StorageLimitBytes, bool BillingEnabled);

public sealed record WorkspaceCreationPolicy(long? MaxWorkspaces)
{
    public bool ServerLimit { get; init; }

    public static WorkspaceCreationPolicy Unlimited { get; } = new((long?)null);

    public void EnsureCreationAllowed(int currentWorkspaceCount)
    {
        if (MaxWorkspaces is null || currentWorkspaceCount < MaxWorkspaces.Value)
        {
            return;
        }

        var formattedLimit = MaxWorkspaces.Value == 1
            ? "1 workspace"
            : $"{MaxWorkspaces.Value:N0} workspaces";
        throw new BillingFeatureDeniedException(
            "max_workspaces",
            ServerLimit
                ? $"This server allows up to {formattedLimit} per account. Contact your administrator for more space."
                : $"You have reached your workspace limit. Your current plan allows up to {formattedLimit}.",
            "limited");
    }
}
