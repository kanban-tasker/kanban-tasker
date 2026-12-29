using System.Net;
using KanbanTasker.Application.Billing;
using Microsoft.Extensions.Caching.Memory;

namespace KanbanTasker.Api.Billing;

internal sealed class BillingReadCache : IBillingReadCache
{
    private readonly IMemoryCache _cache;
    private readonly object _gate = new();
    private readonly Dictionary<string, Lazy<Task<object>>> _flights = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refreshingKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> _knownKeys = new(StringComparer.Ordinal);
    private readonly int _maximumEntries;
    private readonly int _maximumFlights;
    private readonly int _maximumWaiters;
    private int _activeLoads;
    private int _waitingReads;

    public BillingReadCache(IMemoryCache cache, int maximumEntries = 10_000, int maximumFlights = 128, int maximumWaiters = 1_024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFlights);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWaiters);
        _cache = cache;
        _maximumEntries = maximumEntries;
        _maximumFlights = maximumFlights;
        _maximumWaiters = maximumWaiters;
    }

    internal int KnownKeyCount
    {
        get { lock (_gate) return _knownKeys.Count; }
    }

    Task<T> IBillingReadCache.ReadAsync<T>(
        string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh, Func<Task>? beforeRefresh, string? localInvalidationPrefix,
        Func<Task>? prepareRefill) =>
        ReadAsync(key, ttl, async () =>
        {
            if (!forceRefresh && prepareRefill is not null)
            {
                await prepareRefill();
            }

            if (forceRefresh && beforeRefresh is not null)
            {
                await beforeRefresh();
            }

            return await factory();
        }, cancellationToken, forceRefresh, localInvalidationPrefix);

    public async Task<T> ReadAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken,
        bool forceRefresh = false,
        string? refreshInvalidationPrefix = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_waitingReads >= _maximumWaiters) throw CapacityUnavailable();
            _waitingReads++;
        }

        try
        {
            return await ReadCoreAsync(key, ttl, factory, cancellationToken, forceRefresh, refreshInvalidationPrefix);
        }
        finally
        {
            lock (_gate) _waitingReads--;
        }
    }

    private async Task<T> ReadCoreAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken,
        bool forceRefresh,
        string? refreshInvalidationPrefix)
    {
        Lazy<Task<object>> flight;
        lock (_gate)
        {
            if (forceRefresh && !_refreshingKeys.Contains(key))
            {
                Remove(key);
                if (refreshInvalidationPrefix is not null)
                {
                    InvalidatePrefix(refreshInvalidationPrefix);
                }
            }

            if (_cache.TryGetValue(key, out T? cached) && cached is not null) return cached;
            if (!_flights.TryGetValue(key, out flight!))
            {
                EnsureLoadCapacity();
                Lazy<Task<object>>? created = null;
                created = new Lazy<Task<object>>(() => LoadAsync(key, ttl, factory, created!),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                flight = created;
                _flights.Add(key, flight);
                if (forceRefresh) _refreshingKeys.Add(key);
                _knownKeys[key] = flight;
                _activeLoads++;
            }
        }

        var value = await flight.Value.WaitAsync(cancellationToken);
        return value is T typed ? typed : throw new InvalidOperationException("Billing cache value had an unexpected type.");
    }

    public void Invalidate(string key)
    {
        lock (_gate) Remove(key);
    }

    public void InvalidatePrefix(string prefix)
    {
        lock (_gate)
        {
            foreach (var key in _knownKeys.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                Remove(key);
            }
        }
    }

    private void Remove(string key)
    {
        _flights.Remove(key);
        _refreshingKeys.Remove(key);
        _knownKeys.Remove(key);
        _cache.Remove(key);
    }

    private void EnsureLoadCapacity()
    {
        // Invalidating a flight removes its right to publish, not the outstanding
        // provider operation. Keep counting it until it actually completes.
        if (_activeLoads >= _maximumFlights) throw CapacityUnavailable();
        if (_knownKeys.Count < _maximumEntries) return;

        var disposable = _knownKeys.Keys.FirstOrDefault(key => !_flights.ContainsKey(key));
        if (disposable is null) throw CapacityUnavailable();
        Remove(disposable);
    }

    private static BillingGatewayException CapacityUnavailable() => new(
        HttpStatusCode.ServiceUnavailable, "Billing reads are busy",
        "Please wait a moment and refresh Billing again.", null, null,
        "billing_read_capacity_exceeded", TimeSpan.FromSeconds(1));

    private async Task<object> LoadAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory, Lazy<Task<object>> owner)
    {
        try
        {
            var value = await factory();
            lock (_gate)
            {
                if (!_flights.TryGetValue(key, out var current) || !ReferenceEquals(current, owner))
                {
                    throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing access changed",
                        "Refresh Billing access before continuing.", null, null, "billing_access_refresh_required")
                        { CacheRejectionReason = BillingCacheRejectionReason.RefillOwnershipLost };
                }
                var entryOptions = new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl };
                entryOptions.RegisterPostEvictionCallback((_, _, _, _) => ForgetExpired(key, owner));
                _cache.Set(key, value!, entryOptions);
            }
            return value!;
        }
        finally
        {
            lock (_gate)
            {
                _activeLoads--;
                if (_flights.TryGetValue(key, out var current) && ReferenceEquals(current, owner))
                {
                    _flights.Remove(key);
                    _refreshingKeys.Remove(key);
                    if (!_cache.TryGetValue(key, out _)) _knownKeys.Remove(key);
                }
            }
        }
    }

    private void ForgetExpired(string key, object owner)
    {
        lock (_gate)
        {
            if (_knownKeys.TryGetValue(key, out var current) && ReferenceEquals(current, owner) && !_flights.ContainsKey(key))
            {
                _knownKeys.Remove(key);
            }
        }
    }
}
