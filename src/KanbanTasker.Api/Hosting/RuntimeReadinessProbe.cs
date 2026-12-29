using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Hosting;

/// <summary>One bounded dependency probe shared by overlapping health requests.</summary>
public sealed class RuntimeReadinessProbe(
    IDbContextFactory<KanbanDbContext> factory,
    RuntimeProfile profile,
    RuntimeServingState serving,
    IRuntimeAdmissionState ownership,
    TimeProvider clock,
    ILogger<RuntimeReadinessProbe> logger,
    IRequestRateLimiter? rateLimiter = null,
    ISharedStateSchemaReadiness? sharedSchema = null,
    CapacityHumanPhasePolicy? humanPhase = null) : IDisposable
{
    private readonly object synchronization = new();
    private readonly CancellationTokenSource lifetime = new();
    private ProbeResult? cached;
    private TaskCompletionSource<bool>? pending;
    private bool disposed;

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        if (!CanServe()) return false;
        TaskCompletionSource<bool> probe;
        var start = false;
        lock (synchronization)
        {
            if (disposed) return false;
            if (cached is not null && clock.GetElapsedTime(cached.Started) < TimeSpan.FromSeconds(5))
                return cached.Ready && CanServe();

            if (pending is null)
            {
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                start = true;
            }
            probe = pending;
        }

        if (start) _ = CompleteProbeAsync(probe);
        // A cancelled health request cannot cancel the shared dependency check.
        return await probe.Task.WaitAsync(cancellationToken) && CanServe();
    }

    private async Task CompleteProbeAsync(TaskCompletionSource<bool> probe)
    {
        var started = clock.GetTimestamp();
        var ready = false;
        try
        {
            ready = await CheckDatabaseAsync(lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // Disposal leaves all waiters unready, rather than an unobserved task.
        }
        finally
        {
            lock (synchronization)
            {
                cached = new(started, ready);
                if (ReferenceEquals(pending, probe)) pending = null;
                probe.TrySetResult(ready);
                if (disposed) lifetime.Dispose();
            }
        }
    }

    private bool CanServe() => (humanPhase?.IsOpen ?? true)
        && !Volatile.Read(ref disposed) && serving.IsInitialized && !serving.IsDraining
        && ownership.IsAvailable
        // The startup activation gate remains separate from transport readiness.
        && (profile.SharedState.Provider == SharedStateProvider.Memory
            || rateLimiter is ISharedRateLimitReadiness { IsReady: true });

    private async Task<bool> CheckDatabaseAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await using var db = await factory.CreateDbContextAsync(deadline.Token);
            db.Database.SetCommandTimeout(3);
            if (!await db.Database.CanConnectAsync(deadline.Token)) return false;
            if (profile.Runtime.Migrations == RuntimeMigrations.Explicit)
                await SchemaCompatibilityValidator.RequireAppliedMigrationsAsync(db, deadline.Token);
            await RuntimeProtocol.RequireCompatibleAsync(db, profile, deadline.Token);
            if (profile.SharedState.Provider == SharedStateProvider.Postgres)
                return sharedSchema is not null && await sharedSchema.IsReadyAsync(deadline.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Runtime readiness dependency check failed. ErrorType={ErrorType}", exception.GetType().Name);
            return false;
        }
    }

    public void Dispose()
    {
        lock (synchronization)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            if (pending is null) lifetime.Dispose();
        }
    }

    private sealed record ProbeResult(long Started, bool Ready);
}
