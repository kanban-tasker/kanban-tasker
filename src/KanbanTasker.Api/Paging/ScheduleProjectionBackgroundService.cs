using KanbanTasker.Application.Agenda;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Paging;

public sealed class ScheduleProjectionBackgroundService(
    IServiceScopeFactory scopes,
    IOptions<ScheduleProjectionOptions> options,
    ILogger<ScheduleProjectionBackgroundService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IScheduleProjectionRepository>();
                await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>()
                    .RunAsync(WorkerSweep.CalendarProjectionRetention, TimeSpan.FromSeconds(options.Value.PollSeconds),
                        async token => { await repository.CleanupExpiredAsync(50, token); }, stoppingToken);
                var candidates = await repository.FindDueAsync(options.Value.WorkerConcurrency, stoppingToken);
                await Parallel.ForEachAsync(candidates, new ParallelOptions
                {
                    MaxDegreeOfParallelism = options.Value.WorkerConcurrency,
                    CancellationToken = stoppingToken
                }, ProcessAsync);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Calendar projection cycle failed. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async ValueTask ProcessAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<ScheduleProjectionProcessor>();
        await processor.ProcessAsync(id, shutdown?.ProcessingToken ?? cancellationToken);
    }
}
