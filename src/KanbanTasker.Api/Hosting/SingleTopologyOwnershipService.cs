using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Hosting;

public sealed class SingleTopologyOwnershipService(
    IRuntimeOwnershipRepository repository,
    IHostApplicationLifetime lifetime,
    TimeProvider clock,
    ILogger<SingleTopologyOwnershipService> logger) : BackgroundService, IRuntimeAdmissionState
{
    private const int LeaseSeconds = 120;
    private readonly Guid _ownerToken = Guid.NewGuid();
    private long _lastRenewalStarted;
    private int _ownsLease;

    public bool IsAvailable => Volatile.Read(ref _ownsLease) == 1 &&
        clock.GetElapsedTime(Volatile.Read(ref _lastRenewalStarted)) < TimeSpan.FromSeconds(LeaseSeconds - 10);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        if (!await repository.TryAcquireAsync(_ownerToken, LeaseSeconds, cancellationToken))
        {
            throw new InvalidOperationException(
                "Another Single-topology server owns this database. Stop it and allow its lease to expire, " +
                "or use a fully qualified Multi deployment. Memory-limited replicas must not run concurrently.");
        }

        Interlocked.Exchange(ref _lastRenewalStarted, started);
        Volatile.Write(ref _ownsLease, 1);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var started = clock.GetTimestamp();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                if (!await repository.RenewAsync(_ownerToken, LeaseSeconds, deadline.Token))
                {
                    LoseOwnership();
                    return;
                }

                Interlocked.Exchange(ref _lastRenewalStarted, started);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown; StopAsync releases only this attempt's ownership.
        }
        catch (Exception exception)
        {
            logger.LogError("Runtime ownership renewal failed. ErrorType={ErrorType}", exception.GetType().Name);
            LoseOwnership();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref _ownsLease, 0);
        await base.StopAsync(cancellationToken);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await repository.ReleaseAsync(_ownerToken, deadline.Token);
        }
        catch (Exception exception)
        {
            // Expiry permits recovery even if the database is unavailable during shutdown.
            logger.LogWarning("Runtime ownership release failed; the lease will expire. ErrorType={ErrorType}", exception.GetType().Name);
        }
    }

    private void LoseOwnership()
    {
        Volatile.Write(ref _ownsLease, 0);
        logger.LogCritical("Runtime ownership was lost. Rejecting new requests and stopping this host.");
        lifetime.StopApplication();
    }
}
