using System.Data;
using System.Diagnostics;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>The legacy row is the shared serialization point, including older Single lease writers.</summary>
internal static class RuntimeAdmissionLock
{
    public static async Task<IDbContextTransaction> BeginAsync(KanbanDbContext db, CancellationToken cancellationToken,
        ILogger? failureLogger = null)
    {
        db.Database.SetCommandTimeout(5);
        var started = Stopwatch.GetTimestamp();
        var phaseStarted = started;
        var phase = "transaction-begin";
        double? transactionBeginMilliseconds = null;
        double? anchorUpdateMilliseconds = null;
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(
                db.Database.IsSqlite() ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, cancellationToken);
            transactionBeginMilliseconds = Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds;
            phase = "anchor-update";
            phaseStarted = Stopwatch.GetTimestamp();
            var affected = await db.Set<RuntimeOwnershipEntity>().Where(row => row.Name == "single")
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.OwnerToken, row => row.OwnerToken), cancellationToken);
            if (affected != 1) throw new InvalidOperationException("The runtime admission anchor is missing.");
            return transaction;
        }
        catch (Exception error)
        {
            if (phase == "transaction-begin") transactionBeginMilliseconds = Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds;
            else anchorUpdateMilliseconds = Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds;
            var elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            try
            {
                if (transaction is not null) await transaction.DisposeAsync();
            }
            finally
            {
                LogStartupFailure(failureLogger, phase, elapsedMilliseconds,
                    transactionBeginMilliseconds, anchorUpdateMilliseconds, error.GetType().Name);
            }
            throw;
        }
    }

    private static void LogStartupFailure(ILogger? logger, string phase, double elapsedMilliseconds,
        double? transactionBeginMilliseconds, double? anchorUpdateMilliseconds, string errorType)
    {
        try
        {
            logger?.LogError(new EventId(2121, "RuntimeAdmissionStartupLockFailure"),
                "Runtime admission startup lock failed. Phase={Phase} ElapsedMilliseconds={ElapsedMilliseconds} " +
                "TransactionBeginMilliseconds={TransactionBeginMilliseconds} AnchorUpdateMilliseconds={AnchorUpdateMilliseconds} ErrorType={ErrorType}",
                phase, elapsedMilliseconds, transactionBeginMilliseconds, anchorUpdateMilliseconds, errorType);
        }
        catch (Exception)
        {
            // An observer failure must not replace the admission or transaction cleanup exception.
        }
    }
}
