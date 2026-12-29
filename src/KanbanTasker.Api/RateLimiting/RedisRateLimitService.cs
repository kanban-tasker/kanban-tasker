using System.Diagnostics;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Owns asynchronous connection startup, counter preparation and fail-closed readiness.</summary>
internal sealed class RedisRateLimitService(
    RedisRateLimitOptions options,
    IHostEnvironment environment,
    RequestRateLimitPolicies policies,
    ILogger<RedisRateLimitService> logger) : BackgroundService, IRequestRateLimiter, ISharedRateLimitReadiness, IAsyncDisposable
{
    private RedisRateLimitConnection? connection;
    private RedisRequestRateLimiter? limiter;
    private long preparedAt;
    private int stopped;

    public bool IsReady => Volatile.Read(ref stopped) == 0 && connection?.IsReady == true
        && Volatile.Read(ref preparedAt) is > 0 and var stamp
        && Stopwatch.GetElapsedTime(stamp) < TimeSpan.FromSeconds(30);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var recoveryWindow = policies.Rules.Max(rule => rule.Window);
        connection = await RedisRateLimitConnection.ConnectAsync(options, environment.EnvironmentName, recoveryWindow, cancellationToken);
        limiter = new RedisRequestRateLimiter(connection, options, environment.EnvironmentName, recoveryWindow);
        await base.StartAsync(cancellationToken);
    }

    public ValueTask<RateLimitDecision> AcquireAsync(RateLimitRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return IsReady && limiter is { } active ? active.AcquireAsync(request, cancellationToken)
            : ValueTask.FromResult(new RateLimitDecision(RateLimitOutcome.Unavailable,
                connection?.RecoveryDelay ?? TimeSpan.FromSeconds(1)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            do { await PrepareAsync(stoppingToken); }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { Volatile.Write(ref preparedAt, 0); }
    }

    private async Task PrepareAsync(CancellationToken stoppingToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var ready = await limiter!.PrepareAsync(policies.Rules, deadline.Token);
            Volatile.Write(ref preparedAt, ready ? started : 0);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            Volatile.Write(ref preparedAt, 0);
            logger.LogWarning("Shared rate-limit preparation failed. ErrorType={ErrorType}", exception.GetType().Name);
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
        var owned = Interlocked.Exchange(ref connection, null);
        if (owned is not null) await owned.DisposeAsync();
    }
}
