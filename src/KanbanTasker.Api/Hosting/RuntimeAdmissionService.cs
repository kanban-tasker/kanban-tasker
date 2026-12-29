using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Hosting;

/// <summary>Process membership gates serving; workflow leases still fence individual durable effects.</summary>
public sealed class RuntimeAdmissionService(
    IRuntimeAdmissionRepository repository,
    RuntimeAdmissionIdentity identity,
    IHostApplicationLifetime lifetime,
    TimeProvider clock,
    ILogger<RuntimeAdmissionService> logger) : BackgroundService, IRuntimeAdmissionState
{
    private const int LeaseSeconds = 120;
    private RuntimeMembership? membership;
    private long lastRenewalStarted;
    private int admitted;

    public bool IsAvailable
    {
        get
        {
            if (Volatile.Read(ref admitted) != 1 || lifetime.ApplicationStopping.IsCancellationRequested) return false;
            if (clock.GetElapsedTime(Volatile.Read(ref lastRenewalStarted)) < TimeSpan.FromSeconds(110)) return true;
            LoseAdmission();
            return false;
        }
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            membership = await repository.TryJoinAsync(identity, Guid.NewGuid(), LeaseSeconds, deadline.Token)
                ?? throw new InvalidOperationException(
                    "Runtime database admission was denied. Check the selected topology, shared configuration, drain state and live members.");
            Interlocked.Exchange(ref lastRenewalStarted, started);
            Volatile.Write(ref admitted, 1);
            await base.StartAsync(cancellationToken);
        }
        catch (Exception error)
        {
            LogStartupFailure(started, deadline.IsCancellationRequested, cancellationToken.IsCancellationRequested, error.GetType().Name);
            throw;
        }
    }

    private void LogStartupFailure(long started, bool deadlineCancelled, bool callerCancelled, string errorType)
    {
        try
        {
            logger.LogError(new EventId(2120, "RuntimeAdmissionStartupFailure"),
                "Runtime admission startup failed. TotalMilliseconds={TotalMilliseconds} " +
                "DeadlineCancelled={DeadlineCancelled} CallerCancelled={CallerCancelled} ErrorType={ErrorType}",
                clock.GetElapsedTime(started).TotalMilliseconds, deadlineCancelled, callerCancelled, errorType);
        }
        catch (Exception)
        {
            // Diagnostics must not replace the original startup failure.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!IsAvailable) return;
                if (!await RenewMembershipAsync(stoppingToken)) return;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError("Runtime admission renewal failed. ErrorType={ErrorType}", error.GetType().Name);
            LoseAdmission();
        }
    }

    private async Task<bool> RenewMembershipAsync(CancellationToken stoppingToken)
    {
        var started = clock.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (!await repository.RenewAsync(membership!, LeaseSeconds, deadline.Token))
            {
                LoseAdmission();
                return false;
            }
            Interlocked.Exchange(ref lastRenewalStarted, started);
            return true;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            // A timed-out renewal does not revoke the last confirmed lease or extend it.
            // The monotonic serving deadline still rejects traffic before that lease expires.
            logger.LogWarning("Runtime admission renewal timed out; retrying within the last confirmed lease.");
            return IsAvailable;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref admitted, 0);
        await base.StopAsync(cancellationToken);
        if (membership is null) return;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await repository.ReleaseAsync(membership, deadline.Token);
        }
        catch (Exception error)
        {
            logger.LogWarning("Runtime member release failed; the lease will expire without changing topology. ErrorType={ErrorType}", error.GetType().Name);
        }
    }

    private void LoseAdmission()
    {
        if (Interlocked.Exchange(ref admitted, 0) != 1) return;
        logger.LogCritical("Runtime membership was lost or drained. Rejecting new requests and stopping worker claims.");
        lifetime.StopApplication();
    }
}
