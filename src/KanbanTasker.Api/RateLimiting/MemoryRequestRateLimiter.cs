using System.Threading.RateLimiting;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Redis-free fixed windows with bounded partitions and bounded pending acquisitions.</summary>
public sealed class MemoryRequestRateLimiter : IRequestRateLimiter, IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<PartitionKey, Entry> _entries = new();
    private readonly Queue<PartitionKey> _cleanupOrder = new();
    private readonly SemaphoreSlim _acquisitions;
    private readonly int _maximumPartitions;
    private volatile bool _disposed;

    public MemoryRequestRateLimiter(int maximumPartitions = 100_000, int maximumPendingAcquisitions = 1_024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPartitions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPendingAcquisitions);
        _maximumPartitions = maximumPartitions;
        _acquisitions = new SemaphoreSlim(maximumPendingAcquisitions, maximumPendingAcquisitions);
    }

    internal int PartitionCount
    {
        get { lock (_sync) return _entries.Count; }
    }

    public async ValueTask<RateLimitDecision> AcquireAsync(RateLimitRequest request, CancellationToken cancellationToken)
    {
        if (!await _acquisitions.WaitAsync(0, cancellationToken))
        {
            return RateLimitDecision.Unavailable;
        }

        Entry? entry = null;
        try
        {
            entry = TryAcquireEntry(request);
            if (entry is null)
            {
                return RateLimitDecision.Unavailable;
            }

            using var lease = await entry.Limiter.AcquireAsync(1, cancellationToken);
            if (_disposed)
            {
                return RateLimitDecision.Unavailable;
            }

            if (lease.IsAcquired)
            {
                return RateLimitDecision.Granted;
            }

            return new RateLimitDecision(RateLimitOutcome.Exhausted,
                lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : request.Rule.Window);
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            return RateLimitDecision.Unavailable;
        }
        finally
        {
            if (entry is not null)
            {
                lock (_sync) entry.Users--;
            }

            _acquisitions.Release();
        }
    }

    private Entry? TryAcquireEntry(RateLimitRequest request)
    {
        var key = new PartitionKey(request.Rule.Name, request.CallerDigest);
        lock (_sync)
        {
            if (_disposed)
            {
                return null;
            }

            if (_entries.TryGetValue(key, out var existing))
            {
                // Configuration changes must not create a second allowance for an
                // existing caller. Composition validates a stable startup policy set.
                if (existing.Rule != request.Rule)
                {
                    return null;
                }

                existing.Users++;
                return existing;
            }

            ReclaimIdleEntries();
            if (_entries.Count >= _maximumPartitions)
            {
                return null;
            }

            var entry = new Entry(request.Rule) { Users = 1 };
            _entries.Add(key, entry);
            _cleanupOrder.Enqueue(key);
            return entry;
        }
    }

    private void ReclaimIdleEntries()
    {
        // Bound cleanup CPU as well as storage. Never evict an active or exhausted
        // window to admit another caller; doing so would reset security allowances.
        var checks = Math.Min(64, _cleanupOrder.Count);
        for (var index = 0; index < checks; index++)
        {
            var key = _cleanupOrder.Dequeue();
            var entry = _entries[key];
            if (entry.Users == 0 && entry.Limiter.IdleDuration is { } idle && idle >= entry.Rule.Window)
            {
                _entries.Remove(key);
                entry.Limiter.Dispose();
            }
            else
            {
                _cleanupOrder.Enqueue(key);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            foreach (var entry in _entries.Values)
            {
                entry.Limiter.Dispose();
            }

            _entries.Clear();
            _cleanupOrder.Clear();
        }

        // An in-flight canceled acquisition may still release its slot while the
        // host drains; SemaphoreSlim has no wait handle here that needs disposal.
    }

    private readonly record struct PartitionKey(string Policy, string CallerDigest);

    private sealed class Entry(RateLimitRule rule)
    {
        public RateLimitRule Rule { get; } = rule;
        public int Users { get; set; }
        public FixedWindowRateLimiter Limiter { get; } = new(new FixedWindowRateLimiterOptions
        {
            PermitLimit = rule.PermitLimit,
            Window = rule.Window,
            QueueLimit = rule.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    }
}
