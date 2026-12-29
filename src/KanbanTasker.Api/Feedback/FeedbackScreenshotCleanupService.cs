using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Workers;
using KanbanTasker.Api.Diagnostics;
using Microsoft.Extensions.Options;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Feedback;

public sealed class FeedbackScreenshotCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptions<FeedbackOptions> options,
    ILogger<FeedbackScreenshotCleanupService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var scope = scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IUserFeedbackService>();
                var interval = TimeSpan.FromMinutes(Math.Clamp(options.Value.Screenshots.CleanupIntervalMinutes, 1, 1440));
                var ran = await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>()
                    .RunAsync(WorkerSweep.FeedbackScreenshots, interval,
                        async token => { await service.CleanupScreenshotsAsync(token); }, stoppingToken);
                SafeTelemetry.RecordWorker("feedback-screenshot-cleanup", ran ? "success" : "not_due", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("feedback-screenshot-cleanup", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogWarning("Feedback screenshot cleanup failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }
}
