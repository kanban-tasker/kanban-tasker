using KanbanTasker.Application.Billing;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class BillingAiCreditSnapshotServiceTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task ReadAsync_ForcedEntitlementsCompleteBeforeUsageWhileOrdinaryReadsRemainParallel(bool forceRefresh, int expectedUsageCalls)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ControlledSnapshotSource(async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return CreateEntitlements(aiEnabled: true);
        });
        var pending = new BillingAiCreditSnapshotService(source, TimeProvider.System)
            .ReadAsync("account-1", "ai_credits", forceRefresh, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expectedUsageCalls, source.UsageCalls);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True((await pending).AiCredits.AiEnabled);
        Assert.Equal(1, source.UsageCalls);
    }

    [Fact]
    public async Task ReadAsync_MismatchRetryAlsoWaitsForEntitlementRefreshBeforeReadingUsage()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ControlledSnapshotSource(async (forceRefresh, token) =>
        {
            if (!forceRefresh)
            {
                return CreateEntitlements(aiEnabled: false);
            }

            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return CreateEntitlements(aiEnabled: true);
        });
        var pending = new BillingAiCreditSnapshotService(source, TimeProvider.System)
            .ReadAsync("account-1", "ai_credits", false, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, source.UsageCalls);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True((await pending).AiCredits.AiEnabled);
        Assert.Equal(2, source.UsageCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_ForcedEntitlementFailureOrCancellationDoesNotAdmitUsage(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var source = new ControlledSnapshotSource((_, _) =>
        {
            if (!cancel)
            {
                return Task.FromException<BillingEntitlements>(new IOException("Isolated entitlement read failed."));
            }

            cancellation.Cancel();
            return Task.FromResult(CreateEntitlements(aiEnabled: true));
        });
        var pending = new BillingAiCreditSnapshotService(source, TimeProvider.System)
            .ReadAsync("account-1", "ai_credits", true, cancellation.Token);
        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => pending);
        }

        Assert.Equal(0, source.UsageCalls);
    }

    [Fact]
    public async Task ReadAsync_OrdinaryAttemptStillObservesStartedEntitlementFailureAndAdmitsBothReads()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new ControlledSnapshotSource((_, _) =>
        {
            cancellation.Cancel();
            return Task.FromException<BillingEntitlements>(new IOException("Isolated entitlement read failed."));
        });
        var pending = new BillingAiCreditSnapshotService(source, TimeProvider.System)
            .ReadAsync("account-1", "ai_credits", false, cancellation.Token);
        await Assert.ThrowsAsync<IOException>(() => pending);
        Assert.Equal(1, source.UsageCalls);
    }

    [Fact]
    public async Task ReadAsync_RereadsBothAuthoritativeValuesWhenRenewalSnapshotsDoNotMatch()
    {
        var source = new SequenceSnapshotSource(
            [CreateEntitlements(aiEnabled: false), CreateEntitlements(aiEnabled: true)],
            [CreateActiveSummary(), CreateActiveSummary()]);
        var service = new BillingAiCreditSnapshotService(source, TimeProvider.System);

        var result = await service.ReadAsync("account-1", "ai_credits", forceRefresh: false, CancellationToken.None);

        Assert.True(result.AiCredits.AiEnabled);
        Assert.Equal(250, result.AiCredits.TotalIncludedRemaining);
        Assert.Equal(2, source.EntitlementCalls);
        Assert.Equal(2, source.UsageSummaryCalls);
        Assert.Equal([false, true], source.ForceRefreshValues);
    }

    [Fact]
    public async Task ReadAsync_FailsClosedWithTypedUnavailableStateWhenAllSnapshotsConflict()
    {
        var source = new SequenceSnapshotSource(
            Enumerable.Repeat(CreateEntitlements(aiEnabled: false), 3),
            Enumerable.Repeat(CreateActiveSummary(), 3));
        var service = new BillingAiCreditSnapshotService(source, TimeProvider.System);

        await Assert.ThrowsAsync<BillingAiCreditSnapshotUnavailableException>(() =>
            service.ReadAsync("account-1", "ai_credits", forceRefresh: false, CancellationToken.None));

        Assert.Equal(3, source.EntitlementCalls);
        Assert.Equal(3, source.UsageSummaryCalls);
        Assert.Equal([false, true, true], source.ForceRefreshValues);
    }

    private static BillingEntitlements CreateEntitlements(bool aiEnabled) =>
        new(
            "kanban_tasker",
            "account-1",
            aiEnabled ? "personal_monthly" : "free",
            "active",
            new Dictionary<string, object?>
            {
                ["ai_assistant"] = aiEnabled,
                ["usage.ai_credits.monthly"] = 250,
                ["usage.ai_credits.rollover"] = true
            });

    private static BillingUsageSummary CreateActiveSummary() =>
        new(
            "kanban_tasker",
            "account-1",
            "ai_credits",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMonths(1),
            Granted: 250,
            Used: 0,
            Reserved: 0,
            Remaining: 250,
            new BillingUsageGrantBreakdown(
                MonthlyIncluded: new BillingUsageGrantBucket(250, 250, 1),
                PurchasedTopUp: new BillingUsageGrantBucket(0, 0, 0),
                Promo: new BillingUsageGrantBucket(0, 0, 0),
                AdminGrant: new BillingUsageGrantBucket(0, 0, 0),
                Other: new BillingUsageGrantBucket(0, 0, 0),
                TotalActive: new BillingUsageGrantBucket(250, 250, 1),
                CurrentPeriodIncluded: new BillingUsageGrantBucket(250, 250, 1),
                RolledOverIncluded: new BillingUsageGrantBucket(0, 0, 0)));

    private sealed class SequenceSnapshotSource(
        IEnumerable<BillingEntitlements> entitlements,
        IEnumerable<BillingUsageSummary> summaries) : IBillingAiCreditSnapshotSource
    {
        private readonly Queue<BillingEntitlements> _entitlements = new(entitlements);
        private readonly Queue<BillingUsageSummary> _summaries = new(summaries);

        public int EntitlementCalls { get; private set; }
        public int UsageSummaryCalls { get; private set; }
        public List<bool> ForceRefreshValues { get; } = [];

        public Task<BillingEntitlements> GetEntitlementsAsync(
            string accountId,
            bool forceRefresh,
            CancellationToken cancellationToken)
        {
            EntitlementCalls++;
            ForceRefreshValues.Add(forceRefresh);
            return Task.FromResult(_entitlements.Dequeue());
        }

        public Task<BillingUsageSummary> GetUsageSummaryAsync(
            string accountId,
            string meterCode,
            CancellationToken cancellationToken)
        {
            UsageSummaryCalls++;
            return Task.FromResult(_summaries.Dequeue());
        }
    }

    private sealed class ControlledSnapshotSource(Func<bool, CancellationToken, Task<BillingEntitlements>> entitlements) : IBillingAiCreditSnapshotSource
    {
        public int UsageCalls { get; private set; }

        public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken) =>
            entitlements(forceRefresh, cancellationToken);

        public Task<BillingUsageSummary> GetUsageSummaryAsync(string accountId, string meterCode, CancellationToken cancellationToken)
        {
            UsageCalls++;
            return Task.FromResult(CreateActiveSummary());
        }
    }
}
