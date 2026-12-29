using KanbanTasker.DataAccess.SharedState;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Billing;

internal sealed class PostgresBillingReadCache : IBillingReadCache
{
    // Allow a healthy cross-worker refill to publish; caller deadlines, SQL admission and ownership stay independent.
    private static readonly TimeSpan ContenderWait = TimeSpan.FromSeconds(4);
    private readonly SharedBillingReadCache cache;
    private readonly BillingLocalReadFlights flights;

    public PostgresBillingReadCache(ISharedBillingReadRepository store, PostgresSharedStateOptions options,
        ILogger<PostgresBillingReadCache> logger, ILoggerFactory? admissionLoggerFactory = null)
    {
        var admissionLogger = BillingAdmissionDiagnostic.CreateLogger(admissionLoggerFactory);
        cache = new(new StoreAdapter(store), options.MaximumFills, options.MaximumReaders,
            options.MaximumBillingPayloadBytes, contenderWait: ContenderWait,
            diagnosticLogger: logger, contenderDelay: ContenderDelay, admissionLogger: admissionLogger,
            failureDiagnostic: BillingReadFailureDiagnostic.Create(admissionLoggerFactory));
        flights = new(options.MaximumReaders, options.MaximumFills, admissionLogger);
    }

    public Task<T> ReadAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh = false) => ReadAsync(key, ttl, factory, cancellationToken, forceRefresh, null, null);

    public Task<T> ReadAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh, Func<Task>? beforeRefresh, string? localInvalidationPrefix,
        Func<Task>? prepareRefill = null)
    {
        if (ttl < TimeSpan.FromMilliseconds(1) || ttl > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(ttl));
        return flights.ReadAsync(key, forceRefresh,
            () => ((IBillingReadCache)cache).ReadAsync(key, ttl, factory, CancellationToken.None,
                forceRefresh, beforeRefresh, localInvalidationPrefix, prepareRefill), cancellationToken);
    }

    internal static TimeSpan ContenderDelay(int attempt)
    {
        var milliseconds = attempt switch { 0 => 100, 1 => 250, _ => 500 };
        return TimeSpan.FromMilliseconds(milliseconds * (0.8 + Random.Shared.NextDouble() * 0.4));
    }

    private sealed class StoreAdapter(ISharedBillingReadRepository store) : IBillingReadStore
    {
        public Task<byte[]?> ReadFreshAsync(string key, CancellationToken cancellationToken) =>
            store.ReadFreshAsync(key, cancellationToken);

        public async Task<SharedBillingRead> ReadOrClaimAsync(string key, Guid owner, TimeSpan lease,
            bool forceRefresh, CancellationToken cancellationToken)
        {
            var result = await store.ReadOrClaimAsync(key, owner, lease, forceRefresh, cancellationToken);
            return result.State is >= 0 and <= 2
                ? new((SharedBillingReadState)result.State, result.Value)
                : throw new InvalidOperationException("Invalid shared Billing read state.");
        }

        public Task<bool> PublishAsync(string key, Guid owner, byte[] value, TimeSpan ttl, CancellationToken cancellationToken) =>
            store.PublishAsync(key, owner, value, ttl, cancellationToken);

        public Task<bool> AbandonAsync(string key, Guid owner, CancellationToken cancellationToken) =>
            store.AbandonAsync(key, owner, cancellationToken);
    }
}
