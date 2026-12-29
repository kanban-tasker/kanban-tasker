using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Paging;

public sealed class TagCatalogBackgroundService(IServiceScopeFactory scopes, IWorkerShutdown shutdown,
    IOptions<TagCatalogOptions> options, ILogger<TagCatalogBackgroundService> logger) : BackgroundService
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
                var repository = scope.ServiceProvider.GetRequiredService<ITagCatalogRepository>();
                var processor = scope.ServiceProvider.GetRequiredService<TagCatalogProcessor>();
                var candidates = await repository.FindPendingAsync(options.Value.WorkspacesPerCycle, stopping.Token);
                foreach (var workspaceId in candidates)
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await processor.AdvanceAsync(workspaceId, options.Value.SourceRowsPerBatch, shutdown.ProcessingToken);
                    }
                    catch (TagCatalogBatchFailureException exception)
                    {
                        await repository.RecordFailureAsync(workspaceId, exception.InvalidationVersion, options.Value.MaximumAttempts, stopping.Token);
                        logger.LogWarning("Tag catalog transaction rolled back. ErrorType={ErrorType}", exception.InnerException?.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested || shutdown.ProcessingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Tag catalog batch failed. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stopping.Token));
    }
}
