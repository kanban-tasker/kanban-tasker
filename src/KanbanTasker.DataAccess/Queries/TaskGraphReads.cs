using System.Data;
using KanbanTasker.DataAccess.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess;

/// <summary>Read sibling collections separately without mixing successive versions of a task.</summary>
public static class TaskGraphReads
{
    public static async Task<List<TaskEntity>> ExportAsync(
        KanbanDbContext db, List<int> boardIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var local = db.Database.IsSqlite() ? BeginRead(db) : null;
        await using var remote = db.Database.IsRelational() && !db.Database.IsSqlite()
            && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ReadIsolation(db), cancellationToken)
            : null;
        return await db.Tasks.AsNoTracking()
            .AsSplitQuery()
            .Include(task => task.Steps)
            .Include(task => task.ActivityEntries)
            .Include(task => task.NoteVersions)
            .Include(task => task.BlockingDependencies)
            .Where(task => boardIds.Contains(task.BoardId))
            .ToListAsync(cancellationToken);
    }

    private static IsolationLevel ReadIsolation(KanbanDbContext db) =>
        db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;

    // Keep the scope read-only and short. A caller's existing transaction stays caller-owned.
    internal static IDisposable? BeginRead(KanbanDbContext db)
    {
        if (!db.Database.IsRelational() || db.Database.CurrentTransaction is not null) return null;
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
