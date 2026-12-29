namespace KanbanTasker.Api.Billing;

/// <summary>Bounded read-only caching. Durable invalidation remains the caller's responsibility.</summary>
public interface IBillingReadCache
{
    Task<T> ReadAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken,
        bool forceRefresh,
        Func<Task>? beforeRefresh,
        string? localInvalidationPrefix,
        // Ordinary misses prepare before claiming shared ownership. Forced reads
        // retain their existing owner-only refresh ordering and skip preparation.
        Func<Task>? prepareRefill = null);
}
