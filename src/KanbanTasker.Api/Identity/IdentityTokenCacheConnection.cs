using KanbanTasker.Api.SharedState;
using StackExchange.Redis;

namespace KanbanTasker.Api.Identity;

internal sealed class IdentityTokenCacheConnection(IdentityTokenCacheOptions options,
    IHostEnvironment environment) : BackgroundService, IAsyncDisposable
{
    private ConnectionMultiplexer? connection;
    private int stopped;

    public bool IsReady => Volatile.Read(ref stopped) == 0 && Volatile.Read(ref connection)?.IsConnected == true;

    public Task<IConnectionMultiplexer> GetReadyAsync() => IsReady
        ? Task.FromResult<IConnectionMultiplexer>(connection!)
        : Task.FromException<IConnectionMultiplexer>(new IdentityTokenCacheUnavailableException());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connected = await RedisConnectionFactory.ConnectAsync(options, environment.EnvironmentName,
                    "kanban-identity-cache", stoppingToken);
                Volatile.Write(ref connection, connected);
                // Reconnect and managed-identity token renewal remain owned by this one multiplexer.
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { /* Never log token-cache transport details. Availability is exposed without credentials. */ }

            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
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
