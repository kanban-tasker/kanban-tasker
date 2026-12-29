using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Services.Maintenance;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed class LocalFileDeletionProcessor(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ILoggerService logger,
    Configuration.ClientEnvironmentOptions clientEnvironment)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task ProcessAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken)) return;
        try
        {
            await BestEffortMaintenanceRunner.RunAsync(
                ProcessCoreAsync,
                logger,
                "Local attachment cleanup was skipped after an unexpected maintenance failure.",
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ProcessCoreAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var jobs = await LocalFileDeletionJobQueries.GetDueAsync(db, now, 50, cancellationToken);
        foreach (var job in jobs)
        {
            try
            {
                DeleteOwnedAttachment(job.StoragePath);
                db.LocalFileDeletionJobs.Remove(job);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                job.AttemptCount++;
                job.NextAttemptAt = now.AddMinutes(Math.Min(Math.Pow(2, job.AttemptCount), 60));
                job.LastError = SafeMessage(ex.Message);
                job.UpdatedAt = now;
                logger.Warn($"Local attachment cleanup will retry. JobId={job.Id}");
            }
            catch (InvalidOperationException ex)
            {
                job.Status = "failed";
                job.LastError = SafeMessage(ex.Message);
                job.UpdatedAt = now;
                logger.Error($"Local attachment cleanup refused an unsafe path. JobId={job.Id}");
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private void DeleteOwnedAttachment(string storagePath)
    {
        var ownedRoot = Path.GetFullPath(clientEnvironment.TasksRoot) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(storagePath);
        if (!candidate.StartsWith(ownedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to delete a file outside Kanban Tasker's attachment directory.");
        }

        if (File.Exists(candidate)) File.Delete(candidate);
    }

    private static string SafeMessage(string? message)
    {
        var value = (message ?? "File deletion failed.").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return value[..Math.Min(value.Length, 500)];
    }
}
