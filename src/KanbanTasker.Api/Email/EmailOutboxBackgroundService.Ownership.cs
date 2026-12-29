using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Api.Email;

public sealed partial class EmailOutboxBackgroundService
{
    private async Task ProcessWithOwnershipAsync(TransactionalEmailOutboxMessageEntity message, CancellationToken cancellationToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = MaintainOwnershipAsync(message, processing, renewal.Token);
        try
        {
            await ProcessClaimedMessageAsync(message, processing.Token);
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task MaintainOwnershipAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationTokenSource processing,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (!await outboxRepository.RenewAsync(message.Id, message.LockedBy, LeaseSeconds, cancellationToken))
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
            logger.LogWarning("Email ownership renewal failed. EmailOutboxMessageId={EmailOutboxMessageId}; ErrorType={ErrorType}",
                message.Id, exception.GetType().Name);
            await processing.CancelAsync();
        }
    }
}
