using Microsoft.Extensions.Caching.Memory;

namespace KanbanTasker.Application.Identity;

/// <summary>A bounded, disposable write-throttling optimization; never an authorization authority.</summary>
internal sealed class UserActivityAttemptCache(int capacity = 10_000) : IDisposable
{
    private readonly object _sync = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = capacity });

    internal int Count => _cache.Count;

    public bool TryBegin(int userProfileId, DateTimeOffset now, TimeSpan interval)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue<DateTimeOffset>(userProfileId, out var previous) && now - previous < interval)
            {
                return false;
            }

            _cache.Set(userProfileId, now, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = interval
            });
            return true;
        }
    }

    public void ForgetFailedAttempt(int userProfileId, DateTimeOffset startedAt)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue<DateTimeOffset>(userProfileId, out var current) && current == startedAt)
            {
                _cache.Remove(userProfileId);
            }
        }
    }

    public void Dispose() => _cache.Dispose();
}
