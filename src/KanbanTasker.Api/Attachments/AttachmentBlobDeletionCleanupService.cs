using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Workers;
using KanbanTasker.Api.Diagnostics;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Attachments;

public sealed class AttachmentBlobDeletionCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptions<AttachmentOptions> options,
    ILogger<AttachmentBlobDeletionCleanupService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);
    private readonly string workerId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        var cleanup = options.Value.BlobDeletionCleanup;
        if (!cleanup.Enabled)
        {
            logger.LogInformation("Attachment blob deletion cleanup worker is disabled.");
            return;
        }

        await DelaySafelyAsync(InitialDelay, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var scope = scopeFactory.CreateScope();
                var queue = scope.ServiceProvider.GetRequiredService<IAttachmentBlobDeletionQueue>();
                var processed = await queue.ProcessDueJobsAsync(workerId, shutdown?.ProcessingToken ?? stoppingToken);
                if (processed > 0)
                {
                    logger.LogInformation(
                        "Processed {AttachmentBlobDeletionJobCount} attachment blob deletion jobs.",
                        processed);
                }
                SafeTelemetry.RecordWorker("attachment-blob-deletion", "success", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("attachment-blob-deletion", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogWarning("Attachment blob deletion cleanup tick failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            await DelaySafelyAsync(GetInterval(), stoppingToken);
        }
    }

    private TimeSpan GetInterval()
    {
        var minutes = options.Value.BlobDeletionCleanup.IntervalMinutes;
        return TimeSpan.FromMinutes(Math.Clamp(minutes <= 0 ? 5 : minutes, 1, 24 * 60));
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
