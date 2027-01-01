using System.Transactions;
using IsolationLevel = System.Data.IsolationLevel;
using KanbanTasker.DataAccess.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess;

/// <summary>Read sibling collections separately without mixing successive versions of a task.</summary>
public static class TaskGraphReads
{
    public static async Task<List<TaskEntity>> ExportAsync(
        KanbanDbContext db, List<int> boardIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var local = db.Database.IsSqlite() ? BeginRead(db) : null;
        await using var remote = !db.Database.IsSqlite() && CanBeginRead(db)
            ? await db.Database.BeginTransactionAsync(ReadIsolation(db), cancellationToken)
            : null;
        // Bind captured IDs together on SQLite without requiring OPENJSON on older SQL Server databases.
        return await ApplyReadMode(db, db.Tasks.AsNoTracking())
            .Include(task => task.Steps)
            .Include(task => task.ActivityEntries)
            .Include(task => task.NoteVersions)
            .Include(task => task.BlockingDependencies)
            .Where(db.Database.IsSqlite()
                ? task => EF.Parameter(boardIds).Contains(task.BoardId)
                : task => boardIds.Contains(task.BoardId))
            .ToListAsync(cancellationToken);
    }

    private static bool CanBeginRead(KanbanDbContext db) =>
        db.Database.IsRelational() && db.Database.CurrentTransaction is null &&
        Transaction.Current is null && db.Database.GetEnlistedTransaction() is null;

    // A caller may own a weaker transaction. Keep the original single statement in that case.
    internal static IQueryable<TaskEntity> ApplyReadMode(KanbanDbContext db, IQueryable<TaskEntity> tasks)
    {
        var isolation = db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel;
        var stable = isolation is IsolationLevel.Serializable or IsolationLevel.Snapshot ||
            (isolation == IsolationLevel.RepeatableRead && db.Database.IsNpgsql());
        return stable ? tasks.AsSplitQuery() : tasks.AsSingleQuery();
    }

    private static IsolationLevel ReadIsolation(KanbanDbContext db) =>
        db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;

    // Keep the scope read-only and short. A caller's existing transaction stays caller-owned.
    internal static IDisposable? BeginRead(KanbanDbContext db)
    {
        if (!CanBeginRead(db)) return null;
        if (!db.Database.IsSqlite())
            return db.Database.BeginTransaction(ReadIsolation(db));

        // BEGIN IMMEDIATE would take the write lock and fail on read-only backup files.
        db.Database.OpenConnection();
        try
        {
            var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
            try
            {
                var enlistment = db.Database.UseTransaction(transaction)!;
                return new SqliteRead(db, enlistment, transaction);
            }
            catch
            {
                transaction.Dispose();
                throw;
            }
        }
        catch
        {
            db.Database.CloseConnection();
            throw;
        }
    }

    private sealed class SqliteRead(KanbanDbContext db, IDisposable enlistment, SqliteTransaction transaction) : IDisposable
    {
        public void Dispose()
        {
            try { enlistment.Dispose(); }
            finally
            {
                try { transaction.Dispose(); }
                finally { db.Database.CloseConnection(); }
            }
        }
    }
}
