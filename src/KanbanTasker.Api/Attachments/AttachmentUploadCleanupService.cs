using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Workers;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Attachments;

public sealed class AttachmentUploadCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<AttachmentUploadCleanupService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        await DelaySafelyAsync(InitialDelay, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var scope = scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<ITaskAttachmentService>();
                var expiredCount = 0;
                var ran = await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>()
                    .RunAsync(WorkerSweep.AttachmentUploads, Interval,
                        async token => { expiredCount = await service.CleanupExpiredUploadsAsync(token); }, stoppingToken);
                if (expiredCount > 0)
                {
                    logger.LogInformation("Expired {ExpiredAttachmentUploads} pending attachment uploads.", expiredCount);
                }
                SafeTelemetry.RecordWorker("attachment-upload-cleanup", ran ? "success" : "not_due", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("attachment-upload-cleanup", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogWarning("Attachment upload cleanup failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            // Durable due time controls expensive scans; short discovery permits timely replica takeover.
            await DelaySafelyAsync(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private static async Task DelaySafelyAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
