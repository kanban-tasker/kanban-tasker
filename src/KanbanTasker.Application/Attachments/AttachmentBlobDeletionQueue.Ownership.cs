using KanbanTasker.DataAccess.Entities;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Attachments;

public sealed partial class AttachmentBlobDeletionQueue
{
    private async Task ProcessWithOwnershipAsync(AttachmentBlobDeletionJobEntity job, int leaseSeconds, CancellationToken cancellationToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = MaintainOwnershipAsync(job, leaseSeconds, processing, renewal.Token);
        try
        {
            await ProcessClaimedJobAsync(job, processing.Token);
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task MaintainOwnershipAsync(
        AttachmentBlobDeletionJobEntity job,
        int leaseSeconds,
        CancellationTokenSource processing,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (!await deletionRepository.RenewAsync(job.Id, job.LockedBy, leaseSeconds, cancellationToken))
                {
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal completion or host shutdown ends renewal without releasing another attempt.
        }
        catch (Exception exception)
        {
            logger.LogWarning("Attachment deletion ownership renewal failed. JobId={JobId}; ErrorType={ErrorType}",
                job.Id, exception.GetType().Name);
            await processing.CancelAsync();
        }
    }
}
