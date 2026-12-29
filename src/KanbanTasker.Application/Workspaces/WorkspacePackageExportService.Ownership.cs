using KanbanTasker.DataAccess.Entities;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Workspaces;

public sealed partial class WorkspacePackageExportService
{
    private async Task ProcessWithOwnershipAsync(WorkspaceExportJobEntity job, int leaseSeconds, CancellationToken cancellationToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = MaintainOwnershipAsync(job, leaseSeconds, processing, renewal.Token);
        try
        {
            await ProcessClaimedAsync(job, processing.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && processing.IsCancellationRequested)
        {
            // Ownership loss stops this attempt; its replacement owns the outcome.
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task MaintainOwnershipAsync(
        WorkspaceExportJobEntity job, int leaseSeconds, CancellationTokenSource processing, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (!await attempts.RenewAsync(job.Id, job.LockedBy, leaseSeconds, cancellationToken))
                {
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Completion or shutdown ends renewal without releasing another owner.
        }
        catch (Exception exception)
        {
            logger.LogWarning("Workspace export renewal failed. ExportId={ExportId}; ErrorType={ErrorType}", job.Id, exception.GetType().Name);
            await processing.CancelAsync();
        }
    }
}
