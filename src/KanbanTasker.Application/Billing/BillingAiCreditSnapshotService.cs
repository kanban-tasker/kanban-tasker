namespace KanbanTasker.Application.Billing;

public interface IBillingAiCreditSnapshotSource
{
    Task<BillingEntitlements> GetEntitlementsAsync(
        string accountId,
        bool forceRefresh,
        CancellationToken cancellationToken);

    Task<BillingUsageSummary> GetUsageSummaryAsync(
        string accountId,
        string meterCode,
        CancellationToken cancellationToken);
}

public sealed class BillingAiCreditSnapshotSource(IBillingGateway billingGateway) : IBillingAiCreditSnapshotSource
{
    public Task<BillingEntitlements> GetEntitlementsAsync(
        string accountId,
        bool forceRefresh,
        CancellationToken cancellationToken) =>
        billingGateway.GetEntitlementsAsync(accountId, forceRefresh, cancellationToken);

    public Task<BillingUsageSummary> GetUsageSummaryAsync(
        string accountId,
        string meterCode,
        CancellationToken cancellationToken) =>
        billingGateway.GetUsageSummaryAsync(accountId, meterCode, cancellationToken);
}

public interface IBillingAiCreditSnapshotService
{
    Task<BillingAiCreditSnapshot> ReadAsync(
        string accountId,
        string meterCode,
        bool forceRefresh,
        CancellationToken cancellationToken);
}

public sealed class BillingAiCreditSnapshotService(
    IBillingAiCreditSnapshotSource source,
    TimeProvider timeProvider) : IBillingAiCreditSnapshotService
{
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(500)
    ];

    public async Task<BillingAiCreditSnapshot> ReadAsync(
        string accountId,
        string meterCode,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt <= RetryDelays.Length; attempt++)
        {
            var refreshAttempt = forceRefresh || attempt > 0;
            var entitlementsTask = source.GetEntitlementsAsync(accountId, refreshAttempt, cancellationToken);
            // A forced entitlement refill invalidates usage authority before it completes.
            if (refreshAttempt)
            {
                await entitlementsTask;
                cancellationToken.ThrowIfCancellationRequested();
            }
            var usageSummaryTask = source.GetUsageSummaryAsync(accountId, meterCode, cancellationToken);
            await Task.WhenAll(entitlementsTask, usageSummaryTask);

            try
            {
                var entitlements = entitlementsTask.Result;
                var usageSummary = usageSummaryTask.Result;
                return new BillingAiCreditSnapshot(
                    entitlements,
                    usageSummary,
                    BillingAiCreditNormalizer.Normalize(entitlements, usageSummary));
            }
            catch (BillingAiCreditSnapshotMismatchException)
            {
                if (attempt < RetryDelays.Length)
                {
                    await Task.Delay(RetryDelays[attempt], timeProvider, cancellationToken);
                }
            }
        }

        throw new BillingAiCreditSnapshotUnavailableException();
    }
}

public sealed record BillingAiCreditSnapshot(
    BillingEntitlements Entitlements,
    BillingUsageSummary UsageSummary,
    BillingAiCredits AiCredits);

public sealed class BillingAiCreditSnapshotUnavailableException()
    : Exception("Billing account data did not converge to a coherent authoritative snapshot.");
