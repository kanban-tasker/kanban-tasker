using System.Threading.RateLimiting;
using KanbanTasker.Application.DelegatedAccess;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>Per-process tool execution. Only active or queued callers have entries.</summary>
public sealed class McpWorkSlots(McpConcurrencyOptions options) : IDisposable
{
    private readonly int userWrites = Math.Min(options.WritesPerUser, options.Writes);
    private readonly ConcurrencyLimiter reads = Lane(options.Reads, options.Reads);
    private readonly ConcurrencyLimiter writes = Lane(options.Writes, options.WriteQueueLimit);
    private readonly Dictionary<(int Profile, bool Mutation), int> callers = new();
    private readonly object sync = new();

    private static ConcurrencyLimiter Lane(int permits, int queue) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = permits, QueueLimit = queue, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    public async Task<McpWorkLease?> TryAcquireAsync(int profileId, bool mutation, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(profileId);
        cancellationToken.ThrowIfCancellationRequested();
        var key = (profileId, mutation);
        lock (sync)
        {
            var count = callers.GetValueOrDefault(key);
            if (count >= (mutation ? userWrites : 2)) return null;
            callers[key] = count + 1;
        }

        var transferred = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(mutation ? options.WriteQueueMilliseconds : options.QueueMilliseconds);
            var permit = await (mutation ? writes : reads).AcquireAsync(1, timeout.Token);
            if (!permit.IsAcquired)
            {
                permit.Dispose();
                return null;
            }
            var counter = mutation ? McpAdmissionMetrics.Writes : McpAdmissionMetrics.Reads;
            counter.Add(1);
            var lease = new McpWorkLease(cancellationToken, () =>
            {
                counter.Add(-1);
                permit.Dispose();
                ReleaseCaller(key);
            });
            transferred = true;
            return lease;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (!transferred) ReleaseCaller(key);
        }
    }

    private void ReleaseCaller((int Profile, bool Mutation) key)
    {
        lock (sync)
        {
            if (callers[key] == 1) callers.Remove(key);
            else callers[key]--;
        }
    }

    public void Dispose()
    {
        reads.Dispose();
        writes.Dispose();
    }
}

public sealed class McpWorkLease(CancellationToken cancellationToken, Action release) : IDelegatedToolLease
{
    private Action? releaseOnce = release;
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref releaseOnce, null)?.Invoke();
        return ValueTask.CompletedTask;
    }
}
