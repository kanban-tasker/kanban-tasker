using System.Net;
using KanbanTasker.Api.SharedState;
using StackExchange.Redis;

namespace KanbanTasker.Api.Billing;

/// <summary>A dedicated cache transport; tokens and security counters never share this eviction budget.</summary>
internal sealed class RedisBillingCacheService(RedisBillingCacheOptions options, IHostEnvironment environment,
    ILogger<RedisBillingCacheService> logger, ILoggerFactory? loggerFactory = null) : BackgroundService, IBillingReadCache, IAsyncDisposable
{
    private readonly BillingReadFailureDiagnostic? failureDiagnostic = BillingReadFailureDiagnostic.Create(loggerFactory);
    private ConnectionMultiplexer? connection;
    private RedisBillingReadCache? cache;
    private int stopped;

    internal bool IsReady => Volatile.Read(ref stopped) == 0
        && connection?.IsConnected == true && Volatile.Read(ref cache) is not null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                connection = await RedisConnectionFactory.ConnectAsync(options, environment.EnvironmentName,
                    "kanban-billing-reads", stoppingToken);
                var store = new RedisBillingReadStore(connection, environment.EnvironmentName, options.Deployment,
                    options.MaximumPayloadBytes, options.MaximumPendingCommands);
                Volatile.Write(ref cache, new RedisBillingReadCache(store, options.MaximumFills,
                    options.MaximumReaders, options.MaximumPayloadBytes, diagnosticLogger: logger,
                    failureDiagnostic: failureDiagnostic));
                // The multiplexer owns reconnect and managed-identity token renewal.
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Shared Billing cache connection unavailable. ErrorType={ErrorType}", exception.GetType().Name);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public Task<T> ReadAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh, Func<Task>? beforeRefresh, string? localInvalidationPrefix,
        Func<Task>? prepareRefill = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref stopped) != 0 || connection?.IsConnected != true || Volatile.Read(ref cache) is not { } ready)
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing cache unavailable",
                "Please try again shortly.", null, null, "billing_read_unavailable", TimeSpan.FromSeconds(1));

        return ((IBillingReadCache)ready).ReadAsync(key, ttl, factory, cancellationToken,
            forceRefresh, beforeRefresh, localInvalidationPrefix, prepareRefill);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref stopped, 1);
        await base.StopAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref stopped, 1);
        base.Dispose();
        if (ExecuteTask is { } executing)
        {
            try { await executing; }
            catch (OperationCanceledException) { }
        }
        var owned = Interlocked.Exchange(ref connection, null);
        if (owned is not null) await owned.DisposeAsync();
    }
}
