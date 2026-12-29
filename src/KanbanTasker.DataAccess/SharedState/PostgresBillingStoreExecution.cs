using System.Diagnostics;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.SharedState;

internal static class PostgresBillingStoreExecution
{
    private static readonly TimeSpan WorkBudget = TimeSpan.FromSeconds(4);

    public static async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(WorkBudget);
        try
        {
            try
            {
                return await AttemptAsync();
            }
            catch (SharedStateCommandRejectedException error) when (CanRetry(error))
            {
                // Acquisition never dispatched SQL; LockContention confirms the single
                // store statement rolled back. Full unwind precedes the same owner/payload
                // retry. Never repeat a provider factory or an uncertain database outcome.
                CheckDeadline();
                if (error.Reason == SharedStateCommandRejection.LockContention)
                    await Task.Delay(Random.Shared.Next(10, 31), budget.Token);
                return await AttemptAsync();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            throw new TimeoutException("The shared Billing cache operation exceeded its bounded deadline.");
        }

        async Task<T> AttemptAsync()
        {
            CheckDeadline();
            var result = await operation(budget.Token);
            CheckDeadline();
            return result;
        }

        void CheckDeadline()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested || Stopwatch.GetElapsedTime(started) >= WorkBudget)
                throw new TimeoutException("The shared Billing cache operation exceeded its bounded deadline.");
        }
    }

    private static bool CanRetry(SharedStateCommandRejectedException error) =>
        error.Reason == SharedStateCommandRejection.Acquisition
        || (error.Reason == SharedStateCommandRejection.LockContention
            && System.Transactions.Transaction.Current is null);
}
