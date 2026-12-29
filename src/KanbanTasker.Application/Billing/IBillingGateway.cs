using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Billing;

public interface IBillingGateway
{
    bool IsEnabled { get; }

    // Presentation only. Access always comes from the account entitlements.
    bool UsesManagedCatalog => false;

    Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default);

    Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default);

    Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default);

    Task<BillingEntitlements> GetEntitlementsAsync(string accountId, CancellationToken cancellationToken = default);

    Task<BillingEntitlements> GetEntitlementsAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default);

    Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(
        string accountId,
        string email,
        string displayName,
        BillingCheckoutRequest request,
        CancellationToken cancellationToken = default);

    Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(
        string accountId,
        BillingCheckoutFinalizeRequest request,
        CancellationToken cancellationToken = default);

    Task<BillingPortalResponse> CreatePortalSessionAsync(
        string accountId,
        BillingPortalRequest request,
        CancellationToken cancellationToken = default);

    Task UpdateAccountContactAsync(
        string accountId,
        string email,
        string displayName,
        CancellationToken cancellationToken = default);

    Task<BillingUsageQuoteResponse> QuoteUsageAsync(
        string accountId,
        BillingUsageQuoteRequest request,
        CancellationToken cancellationToken = default);

    Task<BillingUsageReserveResponse> ReserveUsageAsync(
        string accountId,
        BillingUsageReserveRequest request,
        CancellationToken cancellationToken = default);

    Task<BillingUsageCommitResponse> CommitUsageAsync(
        BillingUsageCommitRequest request,
        CancellationToken cancellationToken = default);

    Task ReleaseUsageAsync(
        BillingUsageReleaseRequest request,
        CancellationToken cancellationToken = default);

    Task<BillingUsageCommitResponse> CommitUsageAsync(string accountId, BillingUsageCommitRequest request,
        CancellationToken cancellationToken = default) => CommitUsageAsync(request, cancellationToken);

    Task ReleaseUsageAsync(string accountId, BillingUsageReleaseRequest request,
        CancellationToken cancellationToken = default) => ReleaseUsageAsync(request, cancellationToken);

    Task<BillingUsageSummary> GetUsageSummaryAsync(
        string accountId,
        string? meterCode = null,
        CancellationToken cancellationToken = default);

    Task<AppleTransactionResolution> ResolveAppleTransactionAsync(string accountId, string signedTransactionInfo,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("Apple resolution is unavailable.");

    Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(
        string accountId,
        string email,
        string displayName,
        AppleTransactionVerifyRequest request,
        CancellationToken cancellationToken = default);

    Task<ApplePurchaseContext> GetApplePurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Apple purchase context is not supported by this gateway.");

    Task<GooglePlayCatalog> GetGooglePlayCatalogAsync(CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Google Play Billing is not supported by this gateway.");

    Task<GooglePlayPurchaseContext> GetGooglePlayPurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Google Play Billing is not supported by this gateway.");

    Task<GooglePlayPurchaseVerifyResponse> VerifyGooglePlayPurchaseAsync(
        string accountId,
        string email,
        string displayName,
        GooglePlayPurchaseVerifyRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Google Play Billing is not supported by this gateway.");

    Task<BillingAccountDeletionResultDto> DeleteAccountAsync(
        string accountId,
        BillingAccountDeletionRequestDto request,
        CancellationToken cancellationToken = default);
}
