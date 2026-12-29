using System.Text.Json;
using System.Text.Json.Serialization;

namespace KanbanTasker.Application.Billing;

public sealed record BillingPlan(
    string PlanCode,
    string DisplayName,
    string? Description,
    string BillingInterval,
    string? Currency,
    int? UnitAmount,
    IReadOnlyDictionary<string, object?>? Features,
    IReadOnlyDictionary<string, object?>? Entitlements = null,
    bool CheckoutAvailable = true,
    string? CheckoutUnavailableReason = null)
{
    [JsonIgnore]
    public IReadOnlyDictionary<string, object?> EffectiveFeatures
        => Features ?? Entitlements ?? EmptyFeatures;

    private static readonly IReadOnlyDictionary<string, object?> EmptyFeatures =
        new Dictionary<string, object?>();
}

public sealed record BillingStatus(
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

public sealed record BillingEntitlements(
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

public sealed record BillingCheckoutRequest(string PlanCode, string SuccessUrl, string CancelUrl);

public sealed record BillingCheckoutResponse(string CheckoutUrl);

public sealed record BillingCheckoutFinalizeRequest(string Provider, string ProviderSessionId);

public sealed record BillingCheckoutFinalizeResponse(
    string Provider,
    string ProviderSessionId,
    string Status,
    string? CheckoutMode,
    bool Fulfilled,
    int? PurchaseId = null,
    string? SubscriptionId = null,
    string? Message = null,
    BillingCreditGrantSummary? CreditGrant = null);

public sealed record BillingCreditGrantSummary(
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

public sealed record BillingPortalRequest(string ReturnUrl);

public sealed record BillingPortalResponse(
    string? PortalUrl,
    string? Provider = null,
    string? ManagementMode = null,
    string? Message = null);

public sealed record BillingLifecycleSyncResponse(BillingStatus Status);

public sealed record BillingUsageQuoteRequest(
    string MeterCode,
    string FeatureKey,
    int Quantity,
    int? EstimatedInputTokens = null,
    int? EstimatedOutputTokens = null,
    IReadOnlyDictionary<string, object?>? Metadata = null);

public sealed record BillingUsageQuoteResponse(
    string ProductCode,
    string AccountId,
    string MeterCode,
    string FeatureKey,
    int EstimatedQuantity,
    int AvailableQuantity,
    bool Allowed,
    int InsufficientQuantity,
    BillingUsageQuoteBreakdown? Breakdown = null);

public sealed record BillingUsageQuoteBreakdown(
    int BaseCredits,
    int FreshInputTokens,
    int CachedInputTokens,
    int EstimatedOutputTokens,
    double CachedInputWeight,
    double OutputTokenWeight,
    int WeightedTokens,
    int WeightedTokenUnit,
    int VariableCredits);

public sealed record BillingUsageReserveRequest(
    string MeterCode,
    string FeatureKey,
    int Quantity,
    string IdempotencyKey,
    int? EstimatedInputTokens = null,
    int? EstimatedOutputTokens = null,
    IReadOnlyDictionary<string, object?>? Metadata = null);

public sealed record BillingUsageReserveResponse(
    string ReservationId,
    string ProductCode,
    string AccountId,
    string MeterCode,
    string FeatureKey,
    int ReservedQuantity,
    DateTimeOffset ExpiresAt,
    string Status);

public sealed record BillingUsageCommitRequest(
    string ReservationId,
    string? IdempotencyKey = null,
    int? ActualQuantity = null,
    string? ProviderRequestId = null,
    string? Model = null,
    int? InputTokens = null,
    int? OutputTokens = null,
    int? CachedInputTokens = null,
    int? CacheWriteTokens = null,
    string? PricingPolicyVersion = null,
    IReadOnlyDictionary<string, object?>? Metadata = null);

public sealed record BillingUsageCommitResponse(
    string UsageEventId,
    string ReservationId,
    int CommittedQuantity,
    int RemainingQuantity);

public sealed record BillingUsageReleaseRequest(string ReservationId, string? Reason = null);

public sealed record BillingUsageSummary(
    string ProductCode,
    string AccountId,
    string MeterCode,
    DateTimeOffset? PeriodStart,
    DateTimeOffset? PeriodEnd,
    int Granted,
    int Used,
    int Reserved,
    int Remaining,
    BillingUsageGrantBreakdown? Breakdown = null,
    DateTimeOffset? NextIncludedCreditExpiryAt = null);

public sealed record BillingUsageGrantBucket(
    int OriginalAmount,
    int RemainingAmount,
    int GrantCount);

public sealed record BillingUsageGrantBreakdown(
    BillingUsageGrantBucket MonthlyIncluded,
    BillingUsageGrantBucket PurchasedTopUp,
    BillingUsageGrantBucket Promo,
    BillingUsageGrantBucket AdminGrant,
    BillingUsageGrantBucket Other,
    BillingUsageGrantBucket TotalActive,
    BillingUsageGrantBucket? CurrentPeriodIncluded = null,
    BillingUsageGrantBucket? RolledOverIncluded = null);

public sealed record BillingAiCredits(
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

public sealed record AppleTransactionVerifyRequest(string? SignedTransactionInfo, string? TransactionId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RecoverSubscription { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ApplyMissedPurchase { get; init; }
}
public sealed record AppleSignedTransactionRequest(string SignedTransactionInfo);

/// <summary>A transaction-processing decision; finish permission is not an entitlement or ownership transfer.</summary>
public sealed record AppleTransactionResolution(int Version, string Disposition, bool FinishAllowed,
    string? SubscriptionState, string AccountScope, string TransactionId, string Environment, string ProductId, string ProductType)
{
    /// <summary>Only acknowledges proven expired delivery to a deleted owner. The current account receives no benefits.</summary>
    public const string HistoricalDeliveryAcknowledged = "historical_delivery_acknowledged";
    /// <summary>Explicit rejection of an expired Sandbox simulation. No purchase was fulfilled.</summary>
    public const string SandboxTestDeclined = "sandbox_test_declined";
}

public sealed record ApplePurchaseContext(string AppAccountToken)
{
    public string[]? RecoveryEnvironments { get; init; }
    public int? ResolutionVersion { get; init; }
    public string? AccountScope { get; init; }

    /// <summary>Staging checkout hints only. An empty list allows no new test purchases. Absent on older servers.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SandboxSubscriptionProducts { get; init; }
}

public sealed record AppleTransactionVerifyResponse(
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
    BillingCreditGrantSummary? CreditGrant = null,
    bool? SubscriptionEntitled = null);

public sealed record GooglePlayCatalogItem(
    string PlanCode,
    string ProductId,
    string ProductType,
    string? BasePlanId,
    int? CreditAmount);

public sealed record GooglePlayCatalog(
    string PackageName,
    IReadOnlyList<GooglePlayCatalogItem> Items);

public sealed record GooglePlayPurchaseContext(string ObfuscatedAccountId);

public sealed record GooglePlayPurchaseVerifyRequest(
    string PurchaseToken,
    string ProductId,
    string ProductType);

public sealed record GooglePlayCreditGrantSummary(
    int Id,
    string ProductCode,
    string PlanCode,
    string MeterCode,
    string GrantType,
    int CreditsGranted,
    int CreditsRemaining,
    DateTimeOffset? CreatedAt = null);

public sealed record GooglePlayPurchaseVerifyResponse(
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
    GooglePlayCreditGrantSummary? CreditGrant = null);
