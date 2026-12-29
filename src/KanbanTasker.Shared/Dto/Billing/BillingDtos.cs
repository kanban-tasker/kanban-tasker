using System.Text.Json;

namespace KanbanTasker.Shared.Dto;

public sealed record BillingPlanDto(
    string PlanCode,
    string DisplayName,
    string? Description,
    string BillingInterval,
    string? Currency,
    int? UnitAmount,
    IReadOnlyDictionary<string, object?>? Features,
    IReadOnlyDictionary<string, object?>? Entitlements = null,
    bool? CheckoutAvailable = null,
    string? CheckoutUnavailableReason = null)
{
    public IReadOnlyDictionary<string, object?> EffectiveFeatures =>
        Features ?? Entitlements ?? EmptyFeatures;

    private static readonly IReadOnlyDictionary<string, object?> EmptyFeatures =
        new Dictionary<string, object?>();
}

public sealed record BillingStatusDto(
    string ProductCode,
    string AccountId,
    string? PlanCode,
    string SubscriptionStatus,
    DateTimeOffset? CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    string? Provider,
    string? ManagementMode = null,
    string? ManagementMessage = null,
    string? PendingPlanCode = null,
    string? PendingProductId = null,
    DateTimeOffset? PendingEffectiveDate = null,
    string? AccessSource = null,
    string? AccessGrantType = null,
    DateTimeOffset? AccessExpiresAt = null,
    DateTimeOffset? CurrentPeriodStart = null);

public sealed record BillingEntitlementsDto(
    string ProductCode,
    string AccountId,
    string? PlanCode,
    string SubscriptionStatus,
    IReadOnlyDictionary<string, object?> Features)
{
    public bool GetBoolean(string key, bool fallback = false)
    {
        if (!Features.TryGetValue(key, out var value))
        {
            return fallback;
        }

        return value switch
        {
            bool boolean => boolean,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            _ => fallback
        };
    }

    public int? GetNumber(string key)
    {
        var number = GetLong(key);
        return number is null ? null : checked((int)number.Value);
    }

    public long? GetLong(string key)
    {
        if (!Features.TryGetValue(key, out var value))
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number => number,
            double number => checked((long)number),
            decimal number => checked((long)number),
            JsonElement { ValueKind: JsonValueKind.Number } number when number.TryGetInt64(out var parsed) => parsed,
            _ => null
        };
    }
}

public sealed record BillingCheckoutRequestDto(string PlanCode, string SuccessUrl, string CancelUrl);

public sealed record BillingCheckoutResponseDto(string CheckoutUrl);

public sealed record BillingCheckoutFinalizeRequestDto(string Provider, string ProviderSessionId);

public sealed record BillingCheckoutFinalizeResponseDto(
    string Provider,
    string ProviderSessionId,
    string Status,
    string? CheckoutMode,
    bool Fulfilled,
    int? PurchaseId = null,
    string? SubscriptionId = null,
    string? Message = null,
    BillingCreditGrantSummaryDto? CreditGrant = null);

public sealed record BillingCreditGrantSummaryDto(
    int Id,
    string ProductCode,
    string PlanCode,
    string MeterCode,
    string GrantType,
    int CreditsGranted,
    int CreditsRemaining,
    string? SourceProvider = null,
    string? SourceType = null,
    string? SourceId = null,
    DateTimeOffset? CreatedAt = null);

public sealed record BillingPortalRequestDto(string ReturnUrl);

public sealed record BillingPortalResponseDto(
    string? PortalUrl,
    string? Provider = null,
    string? ManagementMode = null,
    string? Message = null);

public sealed record BillingLifecycleSyncResponseDto(BillingStatusDto Status);

public sealed record BillingOverviewDto(
    IReadOnlyList<BillingPlanDto> Plans,
    BillingStatusDto Status,
    BillingEntitlementsDto Entitlements,
    BillingUsageSummaryDto? UsageSummary,
    AttachmentStorageUsageDto? StorageUsage = null,
    BillingAiCreditsDto? AiCredits = null, bool? BillingEnabled = null);

public sealed record AttachmentStorageUsageDto(
    long UsedBytes,
    long ReservedBytes,
    long LimitBytes,
    long AvailableBytes,
    bool AttachmentsEnabled,
    double PercentUsed);

public sealed record BillingUsageSummaryDto(
    string ProductCode,
    string AccountId,
    string MeterCode,
    DateTimeOffset? PeriodStart,
    DateTimeOffset? PeriodEnd,
    int Granted,
    int Used,
    int Reserved,
    int Remaining,
    BillingUsageGrantBreakdownDto? Breakdown = null);

public sealed record BillingUsageGrantBucketDto(
    int OriginalAmount,
    int RemainingAmount,
    int GrantCount);

public sealed record BillingUsageGrantBreakdownDto(
    BillingUsageGrantBucketDto MonthlyIncluded,
    BillingUsageGrantBucketDto PurchasedTopUp,
    BillingUsageGrantBucketDto Promo,
    BillingUsageGrantBucketDto AdminGrant,
    BillingUsageGrantBucketDto Other,
    BillingUsageGrantBucketDto TotalActive,
    BillingUsageGrantBucketDto? CurrentPeriodIncluded = null,
    BillingUsageGrantBucketDto? RolledOverIncluded = null);

public sealed record BillingAiCreditsDto(
    bool AiEnabled,
    int MonthlyIncludedAmount,
    int MonthlyIncludedRemaining,
    int PurchasedRemaining,
    int BonusRemaining,
    int OtherRemaining,
    int Used,
    int Reserved,
    int TotalRemaining,
    DateTimeOffset? RefreshesAt,
    int CurrentPeriodIncludedGranted = 0,
    int RolledOverIncludedRemaining = 0,
    int TotalIncludedRemaining = 0,
    DateTimeOffset? NextIncludedGrantAt = null,
    bool RolloverEnabled = false,
    DateTimeOffset? NextIncludedCreditExpiryAt = null);

public sealed record BillingUsageQuoteResponseDto(
    string ProductCode,
    string AccountId,
    string MeterCode,
    string FeatureKey,
    int EstimatedQuantity,
    int AvailableQuantity,
    bool Allowed,
    int InsufficientQuantity,
    BillingUsageQuoteBreakdownDto? Breakdown = null);

public sealed record BillingUsageQuoteBreakdownDto(
    int BaseCredits,
    int FreshInputTokens,
    int CachedInputTokens,
    int EstimatedOutputTokens,
    double CachedInputWeight,
    double OutputTokenWeight,
    int WeightedTokens,
    int WeightedTokenUnit,
    int VariableCredits);

public sealed record AppleTransactionVerifyRequestDto(string? SignedTransactionInfo, string? TransactionId);

public sealed record ApplePurchaseContextDto(string AppAccountToken);

public sealed record AppleTransactionVerifyResponseDto(
    string Provider,
    string ProductCode,
    string PlanCode,
    string Status,
    bool Fulfilled,
    int? PurchaseId,
    string? SubscriptionId,
    string? OriginalTransactionId,
    string? TransactionId,
    string? ProductId,
    BillingCreditGrantSummaryDto? CreditGrant = null,
    bool? SubscriptionEntitled = null);

public sealed record GooglePlayCatalogItemDto(
    string PlanCode,
    string ProductId,
    string ProductType,
    string? BasePlanId,
    int? CreditAmount);

public sealed record GooglePlayCatalogDto(
    string PackageName,
    IReadOnlyList<GooglePlayCatalogItemDto> Items);

public sealed record GooglePlayPurchaseContextDto(string ObfuscatedAccountId);

public sealed record GooglePlayPurchaseVerifyRequestDto(
    string PurchaseToken,
    string ProductId,
    string ProductType);

public sealed record GooglePlayCreditGrantSummaryDto(
    int Id,
    string ProductCode,
    string PlanCode,
    string MeterCode,
    string GrantType,
    int CreditsGranted,
    int CreditsRemaining,
    DateTimeOffset? CreatedAt = null);

public sealed record GooglePlayPurchaseVerifyResponseDto(
    string Provider,
    string ProductCode,
    string PlanCode,
    string ProductId,
    string? BasePlanId,
    string Status,
    bool Fulfilled,
    bool? SubscriptionEntitled,
    int? PurchaseId,
    string? SubscriptionId,
    string FinalizationStatus,
    GooglePlayCreditGrantSummaryDto? CreditGrant = null);
