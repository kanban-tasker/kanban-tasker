using KanbanTasker.Application.Workers;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Hosting;

public sealed class WorkerShutdown : IWorkerShutdown, IDisposable
{
    private readonly CancellationTokenSource processing = new();
    private readonly CancellationTokenRegistration stoppingRegistration;
    private readonly ITimer deadline;
    private readonly IRuntimeAdmissionState? admission;
    private readonly CancellationToken stoppingToken;

    public WorkerShutdown(IHostApplicationLifetime lifetime, IOptions<HostOptions> options, TimeProvider timeProvider,
        IRuntimeAdmissionState? admission = null)
    {
        var budget = options.Value.ShutdownTimeout;
        if (budget <= TimeSpan.Zero || budget > TimeSpan.FromSeconds(30))
            throw new InvalidOperationException("Worker drain must be positive and at most 30 seconds.");

        this.admission = admission;
        stoppingToken = lifetime.ApplicationStopping;
        deadline = timeProvider.CreateTimer(_ => processing.Cancel(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        stoppingRegistration = stoppingToken.Register(() => deadline.Change(budget, Timeout.InfiniteTimeSpan));
    }

    public CancellationToken StoppingToken
    {
        get
        {
            // Observe the monotonic lease deadline before a worker starts another claim batch.
            // RuntimeAdmissionService signals host stopping synchronously on loss.
            if (admission is not null) _ = admission.IsAvailable;
            return stoppingToken;
        }
    }

    public CancellationToken ProcessingToken => processing.Token;

    public void Dispose()
    {
        stoppingRegistration.Dispose();
        try
        {
            // Disposal may follow an early StopAsync caller deadline, before our timer fires.
            // Active workers must not retain permission to continue against disposed services.
            processing.Cancel();
        }
        finally
        {
            deadline.Dispose();
        }
        // Do not dispose the source: an in-flight timer callback can still call Cancel.
        // No wait handle is allocated; the source is collected with this singleton.
    }
}
