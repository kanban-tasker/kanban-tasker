namespace KanbanTasker.Application.Billing;

public static class BillingAiCreditNormalizer
{
    public static BillingAiCredits Normalize(BillingEntitlements entitlements, BillingUsageSummary? usageSummary)
    {
        var monthlyAmount = Math.Max(0, entitlements.GetNumber("usage.ai_credits.monthly") ?? 0);
        var rolloverEnabled = entitlements.GetBoolean("usage.ai_credits.rollover");
        var aiEnabled = entitlements.GetBoolean("ai_assistant");
        var breakdown = usageSummary?.Breakdown;
        var currentBucket = breakdown?.CurrentPeriodIncluded
            ?? (rolloverEnabled ? null : breakdown?.MonthlyIncluded);
        var currentGranted = Math.Max(0, currentBucket?.OriginalAmount ?? 0);
        var currentRemaining = Math.Max(0, currentBucket?.RemainingAmount ?? 0);
        var cappedCurrentRemaining = monthlyAmount > 0 ? Math.Min(currentRemaining, monthlyAmount) : 0;
        var totalIncludedRemaining = Math.Max(0, breakdown?.MonthlyIncluded.RemainingAmount ?? 0);
        var rolledOverRemaining = Math.Max(
            0,
            breakdown?.RolledOverIncluded?.RemainingAmount
                ?? totalIncludedRemaining - cappedCurrentRemaining);
        var purchasedRemaining = Math.Max(0, breakdown?.PurchasedTopUp.RemainingAmount ?? 0);
        var bonusRemaining = Math.Max(0, breakdown?.Promo.RemainingAmount ?? 0);
        var otherRemaining = Math.Max(0, breakdown?.AdminGrant.RemainingAmount ?? 0)
            + Math.Max(0, breakdown?.Other.RemainingAmount ?? 0);
        var reserved = Math.Max(0, usageSummary?.Reserved ?? 0);
        var availableIncluded = aiEnabled ? totalIncludedRemaining : 0;
        var totalRemaining = Math.Max(0, availableIncluded + purchasedRemaining + bonusRemaining + otherRemaining - reserved);
        if (breakdown is not null && totalRemaining != Math.Max(0, usageSummary?.Remaining ?? 0))
        {
            throw new BillingAiCreditSnapshotMismatchException();
        }
        var nextGrantAt = aiEnabled && currentGranted > 0 ? usageSummary?.PeriodEnd : null;

        return new BillingAiCredits(
            aiEnabled,
            monthlyAmount,
            cappedCurrentRemaining,
            purchasedRemaining,
            bonusRemaining,
            otherRemaining,
            Math.Max(0, usageSummary?.Used ?? 0),
            reserved,
            totalRemaining,
            nextGrantAt,
            currentGranted,
            rolledOverRemaining,
            totalIncludedRemaining,
            nextGrantAt,
            rolloverEnabled,
            aiEnabled ? usageSummary?.NextIncludedCreditExpiryAt : null);
    }
}

public sealed class BillingAiCreditSnapshotMismatchException()
    : InvalidOperationException("Billing AI-credit categories do not reconcile with the authoritative remaining balance.");
