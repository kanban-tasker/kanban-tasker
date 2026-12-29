using KanbanTasker.DataAccess.Entities;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Notifications;

public sealed partial class TaskReminderProcessor
{
    private async Task ProcessWithOwnershipAsync(TaskReminderJobEntity job, int leaseSeconds, CancellationToken cancellationToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = MaintainOwnershipAsync(job, leaseSeconds, processing, renewal.Token);
        try
        {
            await ProcessJobAsync(job, processing.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && processing.IsCancellationRequested)
        {
            // A replacement attempt owns the outcome after lease loss.
        }
        finally
        {
            try
            {
                await renewal.CancelAsync();
                await renewing;
            }
            finally
            {
                ObserveAttempt(job, ReminderAttemptPhase.AttemptEnded);
            }
        }
    }

    private async Task MaintainOwnershipAsync(TaskReminderJobEntity job, int leaseSeconds,
        CancellationTokenSource processing, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Min(30, leaseSeconds / 4d));
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);
                if (!await attempts.RenewAsync(job.Id, job.LockedBy, leaseSeconds, cancellationToken))
                {
                    ObserveAttempt(job, ReminderAttemptPhase.LeaseLost);
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stop renewal on completion or process shutdown.
        }
        catch (Exception exception)
        {
            ObserveAttempt(job, ReminderAttemptPhase.LeaseLost);
            logger.LogWarning("Reminder renewal failed. ReminderId={ReminderId}; ErrorType={ErrorType}", job.Id, exception.GetType().Name);
            await processing.CancelAsync();
        }
    }
}
