using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Account;

internal sealed class AccountDeletionRecoveryLease : IAsyncDisposable
{
    private readonly CancellationTokenSource stop;
    private readonly Task renewal;

    public AccountDeletionRecoveryLease(IAccountDeletionOperationRepository operations,
        AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        renewal = RenewAsync(operations, operation);
    }

    public CancellationToken Token => stop.Token;

    private async Task RenewAsync(IAccountDeletionOperationRepository operations, AccountDeletionOperationEntity operation)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                if (await operations.RenewAsync(operation.Id, operation.AttemptToken, stop.Token)) continue;
                await stop.CancelAsync();
                break;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch { await stop.CancelAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await renewal;
        stop.Dispose();
    }
}
