using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Mcp;
using Npgsql;

namespace KanbanTasker.Api.Mcp;

internal sealed class McpReceiptMaintenanceWorker(McpReceiptCapacity store, TimeProvider clock,
    IWorkerShutdown shutdown, ILogger<McpReceiptMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown.StoppingToken);
        int? previousThreshold = null;
        var nextReport = DateTimeOffset.MinValue;
        long pruned = 0;
        while (!shutdown.StoppingToken.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(10);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (await store.SweepAsync(deadline.Token) is { } sweep)
                {
                    pruned += sweep.Pruned;
                    var threshold = sweep.Budget.AlertThreshold;
                    var now = clock.GetUtcNow();
                    if (threshold != previousThreshold || now >= nextReport)
                    {
                        logger.Log(threshold >= 90 ? LogLevel.Error : threshold >= 75 ? LogLevel.Warning : LogLevel.Information,
                            new EventId(2183, "McpReceiptCapacity"), "MCP receipt capacity {Threshold} percent threshold. Used {Used}, maximum {Maximum}, pruned since last report {Pruned}.",
                            threshold, sweep.Budget.Used, sweep.Budget.Maximum, pruned);
                        previousThreshold = threshold;
                        nextReport = now.AddMinutes(threshold >= 75 ? 5 : 30);
                        pruned = 0;
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception exception) when (exception is NpgsqlException or TimeoutException or OperationCanceledException or InvalidOperationException)
            {
                delay = TimeSpan.FromMinutes(1);
                logger.LogWarning("MCP receipt maintenance failed ({ErrorType}).", exception.GetType().Name);
            }
            await Task.Delay(delay, clock, stop.Token);
        }
    }
}
