using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.SharedState;

namespace KanbanTasker.Api.SharedState;

internal sealed class PostgresSharedStateCleanupService(IServiceScopeFactory scopes,
    PostgresSharedStateRetention retention, ILogger<PostgresSharedStateCleanupService> logger,
    IWorkerShutdown shutdown) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown.StoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            do
            {
                await DiscoverAsync(stopping.Token);
            }
            while (await timer.WaitForNextTickAsync(stopping.Token));
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task DiscoverAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>().RunAsync(
                WorkerSweep.SharedStateRetention, TimeSpan.FromSeconds(60), retention.CleanupAsync, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Shared-state retention failed. ErrorType={ErrorType}", exception.GetType().Name);
        }
    }
}
