using System.Collections.Concurrent;
using System.Data.Common;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>Limits MCP checkouts from the shared product pool. REST may use the entire pool.</summary>
internal sealed class McpDatabaseAdmission(IHttpContextAccessor accessor, int permits, int waitMilliseconds)
    : DbConnectionInterceptor, IDisposable
{
    internal static int CheckoutLimit(int poolSize) => poolSize / 2;

    private readonly SemaphoreSlim available = new(permits, permits);
    private readonly ConcurrentDictionary<DbConnection, byte> held = new(ReferenceEqualityComparer.Instance);

    private bool IsMcpRequest => accessor.HttpContext?.Features.Get<McpIngressSlots>() is not null;

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (result.IsSuppressed || !IsMcpRequest) return result;
        if (!await available.WaitAsync(waitMilliseconds, cancellationToken))
            throw new DelegatedCapacityException(false);
        Track(connection);
        return result;
    }

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (result.IsSuppressed || !IsMcpRequest) return result;
        if (!available.Wait(0)) throw new DelegatedCapacityException(false);
        Track(connection);
        return result;
    }

    private void Track(DbConnection connection)
    {
        if (held.TryAdd(connection, 0))
        {
            McpAdmissionMetrics.Database.Add(1);
            return;
        }
        available.Release();
        throw new InvalidOperationException("Database connection is already opening.");
    }

    private void Release(DbConnection connection)
    {
        // Ordinary closes should not take a dictionary write lock.
        if (!held.ContainsKey(connection) || !held.TryRemove(connection, out _)) return;
        McpAdmissionMetrics.Database.Add(-1);
        available.Release();
    }

    public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) => Release(connection);
    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData) => Release(connection);
    public override void ConnectionDisposed(DbConnection connection, ConnectionEndEventData eventData) => Release(connection);

    public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData) => ReleaseAsync(connection);
    public override Task ConnectionDisposedAsync(DbConnection connection, ConnectionEndEventData eventData) => ReleaseAsync(connection);
    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default) => ReleaseAsync(connection);

    private Task ReleaseAsync(DbConnection connection)
    {
        Release(connection);
        return Task.CompletedTask;
    }

    public void Dispose() => available.Dispose();
}
