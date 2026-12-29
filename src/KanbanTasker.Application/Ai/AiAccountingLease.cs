namespace KanbanTasker.Application.Ai;

internal sealed class AiAccountingLease : IAsyncDisposable
{
    private readonly CancellationTokenSource _processing;
    private readonly CancellationTokenSource _renewal = new();
    private readonly Task _maintaining;

    public AiAccountingLease(IAiAccountingPersistence persistence, long id, string token,
        CancellationToken cancellationToken)
    {
        _processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _maintaining = MaintainAsync(persistence, id, token);
    }

    public CancellationToken Token => _processing.Token;

    private async Task MaintainAsync(IAiAccountingPersistence persistence, long id, string token)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), _renewal.Token);
                if (await persistence.RenewAsync(id, token, _renewal.Token)) continue;
                await _processing.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) when (_renewal.IsCancellationRequested) { }
        catch
        {
            // Loss of the renewal channel removes permission to persist a late result.
            await _processing.CancelAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _renewal.CancelAsync();
        await _maintaining;
        _processing.Dispose();
        _renewal.Dispose();
    }
}
