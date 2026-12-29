using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Workers;

namespace KanbanTasker.Api.BillingEvents;

public sealed class BillingInboxRecoveryService(
    IServiceScopeFactory scopeFactory,
    ILogger<BillingInboxRecoveryService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<BillingProductEventProcessor>();
                await processor.RecoverDueAsync(shutdown?.ProcessingToken ?? stoppingToken);
                SafeTelemetry.RecordWorker("billing-inbox", "success", System.Diagnostics.Stopwatch.GetElapsedTime(started));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                SafeTelemetry.RecordWorker("billing-inbox", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(started));
                logger.LogWarning("Billing inbox recovery cycle failed. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
