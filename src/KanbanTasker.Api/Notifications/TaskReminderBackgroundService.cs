using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Workers;
using KanbanTasker.Api.Diagnostics;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class TaskReminderBackgroundService(
    IServiceScopeFactory scopeFactory,
    ITaskReminderWakeupScheduler wakeupScheduler,
    IOptions<NotificationOptions> options,
    ILogger<TaskReminderBackgroundService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private readonly SemaphoreSlim _processing = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        var worker = options.Value.ReminderWorker;
        if (!worker.Enabled)
        {
            logger.LogInformation("Task reminder worker is disabled.");
            return;
        }

        await wakeupScheduler.StartAsync(SafeProcessCycleAsync, stoppingToken);
        await SafeProcessAndRefreshAsync(stoppingToken);

        var interval = TimeSpan.FromSeconds(Math.Clamp(worker.PollIntervalSeconds, 5, 3600));
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await SafeProcessAndRefreshAsync(stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await wakeupScheduler.StopAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    private async Task ProcessAndRefreshAsync(CancellationToken cancellationToken)
    {
        await ProcessCycleAsync(cancellationToken);
        await wakeupScheduler.RefreshAsync(cancellationToken);
    }

    private async Task SafeProcessAndRefreshAsync(CancellationToken cancellationToken)
    {
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await ProcessAndRefreshAsync(cancellationToken);
            SafeTelemetry.RecordWorker("task-reminder", "success", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SafeTelemetry.RecordWorker("task-reminder", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            logger.LogWarning("Task reminder worker cycle failed. ErrorType={ErrorType}", ex.GetType().Name);
        }
    }

    private async Task SafeProcessCycleAsync(CancellationToken cancellationToken)
    {
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await ProcessCycleAsync(cancellationToken);
            SafeTelemetry.RecordWorker(
                "task-reminder",
                "success",
                System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
        }
        catch (OperationCanceledException) when (shutdown?.StoppingToken.IsCancellationRequested == true)
        {
            // The local wakeup can observe the global stop before its scheduler is stopped.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SafeTelemetry.RecordWorker(
                "task-reminder",
                "transient_failure",
                System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            logger.LogWarning(
                "Task reminder scheduled wakeup failed. ErrorType={ErrorType}",
                ex.GetType().Name);
        }
    }

    private async Task ProcessCycleAsync(CancellationToken cancellationToken)
    {
        // Polling and the local wakeup are alternate discovery paths, not extra workers.
        if (!await _processing.WaitAsync(0, cancellationToken)) return;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<ITaskReminderProcessor>();
            var processed = await processor.ProcessDueAsync(shutdown?.ProcessingToken ?? cancellationToken);
            if (processed > 0)
            {
                logger.LogInformation("Processed {Count} task reminder jobs.", processed);
            }
        }
        finally
        {
            _processing.Release();
        }
    }
}
