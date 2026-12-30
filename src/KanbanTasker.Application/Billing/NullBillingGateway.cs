using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Billing;

public sealed record CommunityFeatures(bool AiEnabled, bool AttachmentsEnabled, int MaxWorkspaces, long AccountQuotaBytes, long MaxFileSizeBytes = 0);

public sealed class NullBillingGateway(CommunityFeatures? features = null) : IBillingGateway
{
    public bool HasCommunityPolicy => features is not null;

    private readonly BillingEntitlements OpenEntitlements = new(
        "kanban_tasker",
        "local",
        null,
        "disabled",
        new Dictionary<string, object?>
        {
            ["workspace_access"] = true,
            ["ai_assistant"] = features?.AiEnabled ?? false,
            ["max_workspaces"] = features is { MaxWorkspaces: > 0 } ? features.MaxWorkspaces : null,
            ["max_boards"] = null,
            ["max_tasks"] = null,
            ["max_lists"] = null,
            ["max_list_items"] = null,
            ["attachments.enabled"] = features?.AttachmentsEnabled ?? true,
            ["attachments.storage_bytes"] = features is { AccountQuotaBytes: > 0 } ? features.AccountQuotaBytes : null,
            ["attachments.max_file_size_bytes"] = features?.MaxFileSizeBytes
        });

    public bool IsEnabled => false;

    public Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<BillingPlan>>([]);

    public Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default)
        => Task.FromResult(new BillingStatus(
            "kanban_tasker",
            accountId,
            null,
            "disabled",
            null,
            false,
            null,
            "disabled",
            "Billing is disabled; local/open workspace access is available."));

    public Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default)
        => GetStatusAsync(accountId, cancellationToken);

    public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, CancellationToken cancellationToken = default)
        => Task.FromResult(OpenEntitlements with { AccountId = accountId });

    public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default)
        => GetEntitlementsAsync(accountId, cancellationToken);

    public Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(
        string accountId,
        string email,
        string displayName,
        BillingCheckoutRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(
        string accountId,
        BillingCheckoutFinalizeRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<BillingPortalResponse> CreatePortalSessionAsync(
        string accountId,
        BillingPortalRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task UpdateAccountContactAsync(
        string accountId,
        string email,
        string displayName,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<BillingUsageQuoteResponse> QuoteUsageAsync(
        string accountId,
        BillingUsageQuoteRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Usage metering is disabled.");

    public Task<BillingUsageReserveResponse> ReserveUsageAsync(
        string accountId,
        BillingUsageReserveRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Usage metering is disabled.");

    public Task<BillingUsageCommitResponse> CommitUsageAsync(
        BillingUsageCommitRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Usage metering is disabled.");

    public Task ReleaseUsageAsync(
        BillingUsageReleaseRequest request,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<BillingUsageSummary> GetUsageSummaryAsync(
        string accountId,
        string? meterCode = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new BillingUsageSummary(
            "kanban_tasker",
            accountId,
            meterCode ?? "ai_credits",
            null,
            null,
            0,
            0,
            0,
            0));

    public Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(
        string accountId,
        string email,
        string displayName,
        AppleTransactionVerifyRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<ApplePurchaseContext> GetApplePurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<GooglePlayCatalog> GetGooglePlayCatalogAsync(CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<GooglePlayPurchaseContext> GetGooglePlayPurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<GooglePlayPurchaseVerifyResponse> VerifyGooglePlayPurchaseAsync(
        string accountId,
        string email,
        string displayName,
        GooglePlayPurchaseVerifyRequest request,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Billing is disabled.");

    public Task<BillingAccountDeletionResultDto> DeleteAccountAsync(
        string accountId,
        BillingAccountDeletionRequestDto request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new BillingAccountDeletionResultDto(
            "kanban_tasker",
            accountId,
            true,
            true,
            [],
            []));
}
