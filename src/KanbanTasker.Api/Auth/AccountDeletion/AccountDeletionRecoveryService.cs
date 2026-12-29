using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Workers;

namespace KanbanTasker.Api.Auth;

/// <summary>Bounded polling adapter. Composition remains gated with durable deletion activation.</summary>
public sealed class AccountDeletionRecoveryService(IServiceScopeFactory scopes,
    ILogger<AccountDeletionRecoveryService> logger, IWorkerShutdown? shutdown = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        try
        {
            do
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<AccountDeletionRecoveryProcessor>()
                        .RecoverDueAsync(shutdown?.ProcessingToken ?? stopping.Token);
                    SafeTelemetry.RecordWorker("account-deletion", "success", System.Diagnostics.Stopwatch.GetElapsedTime(started));
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
                catch (Exception exception)
                {
                    logger.LogWarning("Account deletion recovery failed. ErrorType={ErrorType}", exception.GetType().Name);
                    SafeTelemetry.RecordWorker("account-deletion", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(started));
                }
                // Start the delay after the sweep. A fixed timer can tick just before
                // NextAttemptAt and unnecessarily defer ready work for another interval.
                await Task.Delay(TimeSpan.FromSeconds(5), stopping.Token);
            }
            while (!stopping.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }
}
