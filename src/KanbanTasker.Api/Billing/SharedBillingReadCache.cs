using System.Diagnostics;
using System.Net;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Npgsql;
using StackExchange.Redis;

namespace KanbanTasker.Api.Billing;

internal enum RedisBillingReadFailureKind
{
    RedisTimeout,
    RedisConnection,
    RedisServer,
    RedisOther,
    Json,
    Timeout,
    InvalidOperation,
    Other,
    Postgres,
    PostgresTimeout,
    SharedStateAcquisition,
    SharedStateCapacity,
    SharedStateLockContention,
    SharedStateStatementCancellation
}

/// <summary>Coordinates read-only refills. The caller still fences durable account generations.</summary>
internal class SharedBillingReadCache : IBillingReadCache
{
    private readonly IBillingReadStore store;
    private readonly SemaphoreSlim fills;
    private readonly SemaphoreSlim readers;
    private readonly TimeSpan contenderWait;
    private readonly TimeSpan ownerWait;
    private readonly int maximumPayloadBytes;
    private readonly ILogger? diagnosticLogger;
    private readonly Func<int, TimeSpan> contenderDelay;
    private readonly ILogger? admissionLogger;
    private readonly BillingReadFailureDiagnostic? failureDiagnostic;
    private readonly int maximumFills;
    private readonly int maximumReaders;

    public SharedBillingReadCache(
        IBillingReadStore store,
        int maximumFills = 128,
        int maximumReaders = 1024,
        int maximumPayloadBytes = 262_144,
        TimeSpan? contenderWait = null,
        TimeSpan? ownerWait = null,
        ILogger? diagnosticLogger = null,
        Func<int, TimeSpan>? contenderDelay = null,
        ILogger? admissionLogger = null,
        BillingReadFailureDiagnostic? failureDiagnostic = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumFills, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumFills, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumReaders, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumReaders, 4096);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumPayloadBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumPayloadBytes, 1_048_576);
        this.store = store;
        this.maximumPayloadBytes = maximumPayloadBytes;
        this.diagnosticLogger = diagnosticLogger;
        this.admissionLogger = admissionLogger;
        this.failureDiagnostic = failureDiagnostic;
        this.maximumFills = maximumFills;
        this.maximumReaders = maximumReaders;
        this.contenderDelay = contenderDelay ?? (_ => TimeSpan.FromMilliseconds(50));
        fills = new SemaphoreSlim(maximumFills, maximumFills);
        readers = new SemaphoreSlim(maximumReaders, maximumReaders);
        this.contenderWait = ValidateWait(contenderWait ?? TimeSpan.FromSeconds(2));
        this.ownerWait = ValidateWait(ownerWait ?? TimeSpan.FromSeconds(30));
    }

    public async Task<T> ReadAsync<T>(
        string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh = false, Func<Task>? prepareRefill = null)
    {
        if (ttl < TimeSpan.FromMilliseconds(1) || ttl > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(nameof(ttl));
        }

        if (!await readers.WaitAsync(0, cancellationToken))
        {
            BillingAdmissionDiagnostic.Report(admissionLogger, BillingAdmissionPhase.SharedReader,
                maximumReaders - readers.CurrentCount, maximumReaders);
            throw Unavailable();
        }
        try
        {
            var storageKey = typeof(T).FullName + ":" + key;
            if (!forceRefresh && prepareRefill is not null)
            {
                var fresh = await store.ReadFreshAsync(storageKey, cancellationToken);
                if (fresh is not null)
                    return BoundedBillingJson.Deserialize<T>(fresh, maximumPayloadBytes);

                await PrepareRefillAsync(prepareRefill, cancellationToken);
            }

            return await ReadCoreAsync(storageKey, ttl, factory, cancellationToken, forceRefresh);
        }
        catch (Exception exception) when (exception is RedisException or NpgsqlException or JsonException or TimeoutException or InvalidOperationException)
        {
            ReportFailure(exception);
            throw Unavailable();
        }
        finally
        {
            readers.Release();
        }
    }

    Task<T> IBillingReadCache.ReadAsync<T>(
        string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh, Func<Task>? beforeRefresh, string? localInvalidationPrefix,
        Func<Task>? prepareRefill) =>
        ReadAsync(key, ttl, async () =>
        {
            // Only the actual refill owner invokes this callback. Prefix eviction
            // is a local optimization; the callback advances durable usage state.
            if (forceRefresh && beforeRefresh is not null)
            {
                await beforeRefresh();
            }

            return await factory();
        }, cancellationToken, forceRefresh, prepareRefill);

    private async Task PrepareRefillAsync(Func<Task> preparation, CancellationToken cancellationToken)
    {
        if (!await fills.WaitAsync(0, cancellationToken))
        {
            ReportFillRejection(BillingAdmissionPhase.SharedPrepareFill);
            throw Unavailable();
        }

        var pending = CompletePreparationAsync(preparation);
        _ = ObserveAsync(pending);
        await pending.WaitAsync(cancellationToken);
    }

    private async Task CompletePreparationAsync(Func<Task> preparation)
    {
        try
        {
            await preparation();
        }
        finally
        {
            // A cancelled waiter cannot free admission while authentication runs.
            fills.Release();
        }
    }

    private async Task<T> ReadCoreAsync<T>(
        string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken, bool forceRefresh)
    {
        var started = Stopwatch.GetTimestamp();
        var attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await fills.WaitAsync(0, cancellationToken))
            {
                ReportFillRejection(BillingAdmissionPhase.SharedClaimFill);
                throw Unavailable();
            }
            var handedToFill = false;
            try
            {
                var owner = Guid.NewGuid();
                var read = await store.ReadOrClaimAsync(key, owner, TimeSpan.FromSeconds(120), forceRefresh, cancellationToken);
                if (attempts > 0 && read.State != SharedBillingReadState.Pending)
                    BillingReadTiming.Record(BillingReadPhase.CompletedWait, started);
                if (read.State == SharedBillingReadState.Value)
                {
                    return BoundedBillingJson.Deserialize<T>(read.Value!, maximumPayloadBytes);
                }

                if (read.State == SharedBillingReadState.Owner)
                {
                    handedToFill = true;
                    var pending = FillAsync(key, owner, ttl, factory);
                    _ = ObserveAsync(pending);
                    return await pending.WaitAsync(ownerWait, cancellationToken);
                }
            }
            finally
            {
                if (!handedToFill) fills.Release();
            }

            // A force-refresh waiter joins that refresh, rather than starting a
            // second refresh when the first owner publishes its new value.
            forceRefresh = false;
            if (Stopwatch.GetElapsedTime(started) >= contenderWait) throw Unavailable();
            var remaining = contenderWait - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) throw Unavailable();
            var delay = contenderDelay(attempts++);
            await Task.Delay(delay < remaining ? delay : remaining, cancellationToken);
        }
    }

    private async Task<T> FillAsync<T>(string key, Guid owner, TimeSpan ttl, Func<Task<T>> factory)
    {
        using var timing = new BillingReadTiming(BillingReadPhase.RefillOwner);
        try
        {
            var value = await factory();
            var bytes = BoundedBillingJson.Serialize(value, maximumPayloadBytes);
            if (!await store.PublishAsync(key, owner, bytes, ttl, CancellationToken.None))
            {
                ReportOwnershipLoss();
                throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing access changed",
                    "Refresh Billing access before continuing.", null, null, "billing_access_refresh_required", TimeSpan.FromSeconds(1))
                    { CacheRejectionReason = BillingCacheRejectionReason.RefillOwnershipLost };
            }

            return value;
        }
        catch
        {
            try { await store.AbandonAsync(key, owner, CancellationToken.None); }
            catch { /* Do not hide the original failure; expiry bounds a stranded read lease. */ }
            throw;
        }
        finally
        {
            // HTTP cancellation or a forced replacement does not free capacity
            // while the actual provider task is still running.
            fills.Release();
        }
    }

    private static async Task ObserveAsync(Task pending)
    {
        try { await pending; }
        catch { /* Observe late failure after a caller cancelled or reached its deadline. */ }
    }

    private static TimeSpan ValidateWait(TimeSpan value) => value.TotalMilliseconds is >= 1 and <= 30_000
        ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private void ReportFillRejection(BillingAdmissionPhase phase) =>
        BillingAdmissionDiagnostic.Report(admissionLogger, phase, maximumFills - fills.CurrentCount, maximumFills);

    internal static RedisBillingReadFailureKind ClassifyFailure(Exception exception) => exception switch
    {
        SharedStateCommandRejectedException rejected => ClassifySharedStateFailure(rejected.Reason),
        NpgsqlException postgres => ClassifyPostgresFailure(postgres),
        RedisTimeoutException => RedisBillingReadFailureKind.RedisTimeout,
        RedisConnectionException => RedisBillingReadFailureKind.RedisConnection,
        RedisServerException => RedisBillingReadFailureKind.RedisServer,
        RedisException => RedisBillingReadFailureKind.RedisOther,
        JsonException => RedisBillingReadFailureKind.Json,
        TimeoutException => RedisBillingReadFailureKind.Timeout,
        InvalidOperationException => RedisBillingReadFailureKind.InvalidOperation,
        _ => RedisBillingReadFailureKind.Other
    };

    private static RedisBillingReadFailureKind ClassifySharedStateFailure(SharedStateCommandRejection reason) => reason switch
    {
        SharedStateCommandRejection.Acquisition => RedisBillingReadFailureKind.SharedStateAcquisition,
        SharedStateCommandRejection.Capacity => RedisBillingReadFailureKind.SharedStateCapacity,
        SharedStateCommandRejection.LockContention => RedisBillingReadFailureKind.SharedStateLockContention,
        SharedStateCommandRejection.StatementCancellation => RedisBillingReadFailureKind.SharedStateStatementCancellation,
        _ => RedisBillingReadFailureKind.Other
    };

    private static RedisBillingReadFailureKind ClassifyPostgresFailure(NpgsqlException exception) =>
        exception.InnerException is TimeoutException
            ? RedisBillingReadFailureKind.PostgresTimeout
            : RedisBillingReadFailureKind.Postgres;

    private void ReportFailure(Exception exception)
    {
        try
        {
            if (failureDiagnostic is not null)
            {
                failureDiagnostic.Report(ClassifyFailure(exception));
                return;
            }
            diagnosticLogger?.LogWarning(new EventId(2111, "SharedBillingReadFailure"),
                "Shared Billing read failed. FailureKind={FailureKind}; TraceId={TraceId}",
                ClassifyFailure(exception), Activity.Current?.TraceId.ToHexString());
        }
        catch (Exception) { /* Diagnostic provider failure must not replace the original fail-closed result. */ }
    }

    private void ReportOwnershipLoss()
    {
        try
        {
            diagnosticLogger?.LogWarning(new EventId(2113, "BillingRefillOwnershipLost"),
                "Shared Billing refill rejected. Reason={Reason}", BillingCacheRejectionReason.RefillOwnershipLost);
        }
        catch { /* Diagnostics cannot admit an obsolete refill. */ }
    }

    internal static BillingGatewayException Unavailable() => new(
        HttpStatusCode.ServiceUnavailable, "Shared Billing reads are unavailable",
        "Please wait a moment and refresh Billing again.", null, null,
        "billing_shared_cache_unavailable", TimeSpan.FromSeconds(1));
}
