using KanbanTasker.Application.Workspaces;
using KanbanTasker.Application.Workers;
using KanbanTasker.Api.Diagnostics;
using Microsoft.Extensions.Options;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Workspaces;

public sealed class WorkspaceLifecycleBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkspaceLifecycleOptions> options,
    ILogger<WorkspaceLifecycleBackgroundService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private readonly string workerId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        await DelayAsync(TimeSpan.FromSeconds(10), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var scope = scopeFactory.CreateScope();
                var exports = scope.ServiceProvider.GetRequiredService<IWorkspacePackageExportService>();
                await exports.ProcessDueAsync(workerId, shutdown?.ProcessingToken ?? stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                    await scope.ServiceProvider.GetRequiredService<WorkspaceExportArtifactRecovery>()
                        .ProcessDueAsync(shutdown?.ProcessingToken ?? stoppingToken);

                var interval = TimeSpan.FromMinutes(Math.Clamp(options.Value.CleanupIntervalMinutes, 1, 1440));
                await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>()
                    .RunAsync(WorkerSweep.WorkspaceRetention, interval, async token =>
                {
                    await exports.CleanupExpiredAsync(token);
                    await scope.ServiceProvider.GetRequiredService<IWorkspaceLifecycleService>()
                        .PurgeExpiredTombstonesAsync(token);
                    await scope.ServiceProvider.GetRequiredService<KanbanTasker.Application.Lists.ListItemConversionRetention>()
                        .PurgeExpiredAsync(token);
                }, stoppingToken);
                SafeTelemetry.RecordWorker("workspace-lifecycle", "success", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("workspace-lifecycle", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogWarning("Workspace lifecycle background tick failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            await DelayAsync(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try { await Task.Delay(delay, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
