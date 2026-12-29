namespace KanbanTasker.Api.Billing;

/// <summary>Redis retains its existing fixed contender interval and bounded refill contract.</summary>
internal sealed class RedisBillingReadCache : SharedBillingReadCache
{
    public RedisBillingReadCache(RedisBillingReadStore store, int maximumFills = 128, int maximumReaders = 1024,
        int maximumPayloadBytes = 262_144, TimeSpan? contenderWait = null, TimeSpan? ownerWait = null,
        ILogger? diagnosticLogger = null, BillingReadFailureDiagnostic? failureDiagnostic = null)
        : base(store, maximumFills, maximumReaders, maximumPayloadBytes, contenderWait, ownerWait, diagnosticLogger,
            failureDiagnostic: failureDiagnostic)
    {
    }
}
