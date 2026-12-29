using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Workers;

namespace KanbanTasker.Api.Ai;

public sealed class AiAccountingRecoveryService(IServiceScopeFactory scopeFactory,
    ILogger<AiAccountingRecoveryService> logger,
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
                var processor = scope.ServiceProvider.GetRequiredService<AiAccountingRecoveryProcessor>();
                await processor.RecoverDueAsync(shutdown?.ProcessingToken ?? stoppingToken);
                SafeTelemetry.RecordWorker("ai-accounting", "success", System.Diagnostics.Stopwatch.GetElapsedTime(started));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogWarning("AI accounting recovery cycle failed. ErrorType={ErrorType}", exception.GetType().Name);
                SafeTelemetry.RecordWorker("ai-accounting", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(started));
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
