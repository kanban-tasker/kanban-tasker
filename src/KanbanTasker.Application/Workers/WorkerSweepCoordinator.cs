using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Workers;

/// <summary>One durable discovery occurrence across replicas; never substitutes for per-item fencing.</summary>
public sealed class WorkerSweepCoordinator(IWorkerScheduleRepository repository)
{
    public async Task<bool> RunAsync(WorkerSweep sweep, TimeSpan interval,
        Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (interval < TimeSpan.FromSeconds(1) || interval > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(interval));
        cancellationToken.ThrowIfCancellationRequested();
        var attempt = await repository.TryClaimAsync(sweep, cancellationToken);
        if (attempt is null) return false;

        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = RenewAsync(attempt, processing, renewal.Token);
        try
        {
            await operation(processing.Token);
            processing.Token.ThrowIfCancellationRequested();
            return await repository.CompleteAsync(attempt, interval, processing.Token);
        }
        catch when (!processing.IsCancellationRequested)
        {
            try { await repository.DeferAsync(attempt, TimeSpan.FromSeconds(60), processing.Token); }
            catch { /* The bounded lease remains recoverable; do not mask the original sweep failure. */ }
            throw;
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task RenewAsync(WorkerSweepAttempt attempt, CancellationTokenSource processing,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (await repository.RenewAsync(attempt, cancellationToken)) continue;
                await processing.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch { await processing.CancelAsync(); }
    }
}
