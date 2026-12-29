using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Paging;

public sealed class ListItemTagProjectionBackgroundService(IServiceScopeFactory scopes, IWorkerShutdown shutdown,
    IOptions<ListItemTagProjectionOptions> options, ILogger<ListItemTagProjectionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown.StoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IListItemTagProjectionRepository>();
                var processor = scope.ServiceProvider.GetRequiredService<ListItemTagProjectionProcessor>();
                foreach (var listId in await repository.FindPendingAsync(options.Value.ListsPerCycle, stopping.Token))
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await processor.AdvanceAsync(listId, options.Value.SourceRowsPerBatch, shutdown.ProcessingToken);
                    }
                    catch (ListItemTagProjectionFailureException exception)
                    {
                        await repository.RecordFailureAsync(listId, exception.InvalidationVersion, exception.ItemCursor,
                            exception.FailureCount, options.Value.MaximumAttempts, stopping.Token);
                        logger.LogWarning("List tag projection transaction rolled back. ListId={ListId} ErrorType={ErrorType}",
                            listId, exception.InnerException?.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested || shutdown.ProcessingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("List tag projection batch failed. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stopping.Token));
    }
}
