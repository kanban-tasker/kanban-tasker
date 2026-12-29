using KanbanTasker.DataAccess.SharedState;
using Microsoft.Extensions.Caching.Distributed;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Identity;

/// <summary>MSAL L2 adapter. The existing bounded wrapper hashes keys and sanitizes infrastructure errors.</summary>
internal sealed class PostgresIdentityTokenCache(IIdentityTokenRepository store) : IDistributedCache
{
    public byte[]? Get(string key) => store.Get(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => store.GetAsync(key, token);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => store.Set(key, value, Expiration(options));

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        store.SetAsync(key, value, Expiration(options), token);

    public void Refresh(string key) => store.Get(key);

    public async Task RefreshAsync(string key, CancellationToken token = default) => await store.GetAsync(key, token);

    public void Remove(string key) => store.Remove(key);

    public Task RemoveAsync(string key, CancellationToken token = default) => store.RemoveAsync(key, token);

    private static SharedTokenExpiration Expiration(DistributedCacheEntryOptions options)
    {
        if (options.AbsoluteExpiration <= DateTimeOffset.UtcNow
            || options.AbsoluteExpirationRelativeToNow <= TimeSpan.Zero || options.SlidingExpiration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
        return new(options.AbsoluteExpiration?.UtcDateTime, Milliseconds(options.AbsoluteExpirationRelativeToNow),
            Milliseconds(options.SlidingExpiration));
    }

    private static long? Milliseconds(TimeSpan? duration) => duration.HasValue
        ? checked((long)Math.Ceiling(duration.Value.TotalMilliseconds)) : null;
}
