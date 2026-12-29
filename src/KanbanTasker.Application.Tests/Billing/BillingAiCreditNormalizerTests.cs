using KanbanTasker.Application.Billing;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class BillingAiCreditNormalizerTests
{
    [Fact]
    public void Normalize_ReturnsZeroesWhenUsageSummaryIsMissing()
    {
        var entitlements = CreateEntitlements(new Dictionary<string, object?>
        {
            ["ai_assistant"] = true,
            ["usage.ai_credits.monthly"] = 250
        });

        var credits = BillingAiCreditNormalizer.Normalize(entitlements, null);

        Assert.True(credits.AiEnabled);
        Assert.Equal(250, credits.MonthlyIncludedAmount);
        Assert.Equal(0, credits.MonthlyIncludedRemaining);
        Assert.Equal(0, credits.PurchasedRemaining);
        Assert.Equal(0, credits.BonusRemaining);
        Assert.Equal(0, credits.OtherRemaining);
        Assert.Equal(0, credits.Used);
        Assert.Equal(0, credits.Reserved);
        Assert.Equal(0, credits.TotalRemaining);
        Assert.Null(credits.RefreshesAt);
        Assert.Equal(0, credits.TotalIncludedRemaining);
        Assert.Equal(0, credits.RolledOverIncludedRemaining);
    }

    [Fact]
    public void Normalize_PresentsCurrentAndRolledOverIncludedCreditsWithoutCappingTheAggregate()
    {
        var refreshesAt = DateTimeOffset.UtcNow.AddDays(30);
        var entitlements = CreateEntitlements(new Dictionary<string, object?>
        {
            ["ai_assistant"] = true,
            ["usage.ai_credits.monthly"] = 250,
            ["usage.ai_credits.rollover"] = true
        });
        var summary = new BillingUsageSummary(
            "kanban_tasker",
            "account-1",
            "ai_credits",
            DateTimeOffset.UtcNow,
            refreshesAt,
            Granted: 2050,
            Used: 98,
            Reserved: 10,
            Remaining: 2040,
            new BillingUsageGrantBreakdown(
                MonthlyIncluded: new BillingUsageGrantBucket(1550, 1452, 4),
                PurchasedTopUp: new BillingUsageGrantBucket(500, 476, 1),
                Promo: new BillingUsageGrantBucket(100, 90, 1),
                AdminGrant: new BillingUsageGrantBucket(25, 25, 1),
                Other: new BillingUsageGrantBucket(10, 7, 1),
                TotalActive: new BillingUsageGrantBucket(2185, 2050, 8),
                CurrentPeriodIncluded: new BillingUsageGrantBucket(250, 250, 1),
                RolledOverIncluded: new BillingUsageGrantBucket(1300, 1202, 3)),
            NextIncludedCreditExpiryAt: refreshesAt.AddMinutes(5));

        var credits = BillingAiCreditNormalizer.Normalize(entitlements, summary);

        Assert.Equal(250, credits.MonthlyIncludedAmount);
        Assert.Equal(250, credits.MonthlyIncludedRemaining);
        Assert.Equal(250, credits.CurrentPeriodIncludedGranted);
        Assert.Equal(1202, credits.RolledOverIncludedRemaining);
        Assert.Equal(1452, credits.TotalIncludedRemaining);
        Assert.Equal(476, credits.PurchasedRemaining);
        Assert.Equal(90, credits.BonusRemaining);
        Assert.Equal(32, credits.OtherRemaining);
        Assert.Equal(98, credits.Used);
        Assert.Equal(10, credits.Reserved);
        Assert.Equal(2040, credits.TotalRemaining);
        Assert.Equal(refreshesAt, credits.RefreshesAt);
        Assert.Equal(refreshesAt, credits.NextIncludedGrantAt);
        Assert.Equal(refreshesAt.AddMinutes(5), credits.NextIncludedCreditExpiryAt);
        Assert.True(credits.RolloverEnabled);
    }

    [Fact]
    public void Normalize_FreezesSavedIncludedCreditsWhenPersonalIsInactive()
    {
        var entitlements = CreateEntitlements(new Dictionary<string, object?>
        {
            ["ai_assistant"] = false,
            ["usage.ai_credits.monthly"] = 250,
            ["usage.ai_credits.rollover"] = true
        });
        var summary = new BillingUsageSummary(
            "kanban_tasker", "account-1", "ai_credits", null, null,
            Granted: 600, Used: 0, Reserved: 0, Remaining: 100,
            new BillingUsageGrantBreakdown(
                new BillingUsageGrantBucket(500, 500, 2),
                new BillingUsageGrantBucket(100, 100, 1),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(600, 600, 3),
                CurrentPeriodIncluded: new BillingUsageGrantBucket(0, 0, 0),
                RolledOverIncluded: new BillingUsageGrantBucket(500, 500, 2)));

        var credits = BillingAiCreditNormalizer.Normalize(entitlements, summary);

        Assert.False(credits.AiEnabled);
        Assert.Equal(500, credits.TotalIncludedRemaining);
        Assert.Equal(500, credits.RolledOverIncludedRemaining);
        Assert.Equal(100, credits.TotalRemaining);
        Assert.Null(credits.NextIncludedGrantAt);
    }

    [Fact]
    public void Normalize_FailsClosedWhenCategoryTotalsDoNotReconcile()
    {
        var entitlements = CreateEntitlements(new Dictionary<string, object?>
        {
            ["ai_assistant"] = true,
            ["usage.ai_credits.monthly"] = 250,
            ["usage.ai_credits.rollover"] = true
        });
        var summary = new BillingUsageSummary(
            "kanban_tasker", "account-1", "ai_credits", null, null,
            Granted: 250, Used: 0, Reserved: 0, Remaining: 249,
            new BillingUsageGrantBreakdown(
                new BillingUsageGrantBucket(250, 250, 1),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(0, 0, 0),
                new BillingUsageGrantBucket(250, 250, 1),
                CurrentPeriodIncluded: new BillingUsageGrantBucket(250, 250, 1),
                RolledOverIncluded: new BillingUsageGrantBucket(0, 0, 0)));

        Assert.Throws<BillingAiCreditSnapshotMismatchException>(() => BillingAiCreditNormalizer.Normalize(entitlements, summary));
    }

    private static BillingEntitlements CreateEntitlements(IReadOnlyDictionary<string, object?> features) =>
        new(
            "kanban_tasker",
            "account-1",
            "personal_monthly",
            "active",
            features);
}
