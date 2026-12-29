using System.Data;
using System.Runtime.ExceptionServices;
using System.Transactions;
using Npgsql;

namespace KanbanTasker.DataAccess.SharedState;

/// <summary>One retry of the rate store's single, implicitly transactional statement after confirmed rollback.</summary>
internal static class PostgresRateLimitLockRetry
{
    public static async Task<T> ExecuteAsync<T>(Func<Task<T>> operation,
        Func<ConnectionState> connectionState, CancellationToken cancellationToken,
        Func<CancellationToken, Task>? backoff = null, CancellationToken callerCancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await operation();
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable
            && connectionState() == ConnectionState.Open && Transaction.Current is null
            && !cancellationToken.IsCancellationRequested && !callerCancellationToken.IsCancellationRequested)
        {
            // Only this direct server rejection proves the entire rate statement rolled back.
            // Its reader/disposal has unwound before retry; never restart the outer deadline.
            try
            {
                using var retryCancellation = callerCancellationToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, callerCancellationToken) : null;
                var retryToken = retryCancellation?.Token ?? cancellationToken;
                await (backoff ?? DelayAsync)(retryToken);
                retryToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested
                || callerCancellationToken.IsCancellationRequested)
            {
                // No successor statement was dispatched. Preserve confirmed rollback,
                // not a transport-uncertainty classification or a new quarantine.
                // The outer connection still gives original caller cancellation priority.
                ExceptionDispatchInfo.Throw(error);
            }
            return await operation();
        }
    }

    private static Task DelayAsync(CancellationToken cancellationToken) =>
        Task.Delay(Random.Shared.Next(10, 31), cancellationToken);
}
