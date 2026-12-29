using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;
using KanbanTasker.Application.Workers;

namespace KanbanTasker.Application.Workspaces;

/// <summary>Reuses the existing export attempt limit and bounded backoff.</summary>
public sealed class WorkspaceExportArtifactRecovery(
    IWorkspaceExportArtifactRepository artifacts,
    IWorkspaceExportArtifactStorage storage,
    IOptions<WorkspaceLifecycleOptions> options,
    IWorkerShutdown? shutdown = null)
{
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        if (!storage.IsConfigured) return 0;
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var maximumAttempts = Math.Clamp(options.Value.ExportMaxAttempts, 1, 10);
        var ids = await artifacts.FindCleanupDueAsync(Math.Clamp(options.Value.ExportBatchSize, 1, 25), claims.Token);
        var processed = 0;
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            var owned = await artifacts.TryClaimCleanupAsync(id, maximumAttempts, claims.Token);
            if (owned is null) continue;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            await ProcessOwnedAsync(owned, maximumAttempts, deadline.Token);
            processed++;
        }

        return processed;
    }

    private async Task ProcessOwnedAsync(WorkspaceExportArtifactEntity owned, int maximumAttempts, CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await storage.DeleteWithNewLeaseAsync(owned.BlobName, cancellationToken);
            if (outcome == WorkspaceExportArtifactDeleteResult.WriterStillOwnsLease)
            {
                await DeferAsync(owned, maximumAttempts, "workspace_export_writer_lease_active", cancellationToken);
                return;
            }

            await artifacts.CompleteCleanupAsync(owned.Id, owned.LockedBy,
                outcome == WorkspaceExportArtifactDeleteResult.MissingRequiresCreationEvidence, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await DeferAsync(owned, maximumAttempts, "workspace_export_artifact_cleanup_failed", cancellationToken);
        }
    }

    private Task<bool> DeferAsync(WorkspaceExportArtifactEntity owned, int maximumAttempts, string code, CancellationToken cancellationToken) =>
        artifacts.DeferCleanupAsync(owned.Id, owned.LockedBy,
            new WorkspaceExportFailure(owned.CleanupAttemptCount, owned.CleanupAttemptCount >= maximumAttempts,
                Math.Min(1800, 30 * (1 << Math.Min(owned.CleanupAttemptCount - 1, 6))), code,
                "The export artifact requires another owned cleanup attempt."), cancellationToken);
}
