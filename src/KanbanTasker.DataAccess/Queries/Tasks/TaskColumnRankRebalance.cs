using System.Data.Common;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Ranks the authorized candidate set inside the existing mutation transaction, without tracking a column.</summary>
public static class TaskColumnRankRebalance
{
    public static async Task ExecuteAsync(KanbanDbContext db, int boardId, string category, int movedTaskId,
        CancellationToken cancellationToken, TaskMoveGroup? group = null)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Column ranking requires the workspace mutation transaction.");
        if (!db.Database.IsSqlite() && !db.Database.IsNpgsql() && !db.Database.IsSqlServer())
            throw new NotSupportedException("Column ranking requires a supported relational provider.");

        using var query = TaskMoveNeighborQueries.Candidates(db, boardId, category, movedTaskId, group)
            .AsNoTracking().Select(task => new { task.Id, task.PositionKey }).CreateDbCommand();
        var parameters = query.Parameters.Cast<DbParameter>().Cast<object>().ToArray();
        query.Parameters.Clear();
        var sql = BuildSql(db, query.CommandText);
        await db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken);
    }

    private static string BuildSql(KanbanDbContext db, string candidates)
    {
        var helper = db.GetService<ISqlGenerationHelper>();
        var id = helper.DelimitIdentifier("Id");
        var position = helper.DelimitIdentifier("PositionKey");
        var rank = helper.DelimitIdentifier("NewPosition");
        var table = helper.DelimitIdentifier("Tasks");
        // SQLite must freeze the old ordering before the update; PostgreSQL uses the same explicit snapshot.
        var materialized = db.Database.IsSqlServer() ? string.Empty : " MATERIALIZED";
        var prefix = $"WITH candidates AS ({candidates}), ranked AS{materialized} (" +
            $"SELECT {id}, ROW_NUMBER() OVER (ORDER BY {position}, {id}) * {TaskOrdering.PositionKeyStep} AS {rank} FROM candidates) ";
        return db.Database.IsSqlServer()
            ? prefix + $"UPDATE task SET {position} = ranked.{rank} FROM {table} AS task " +
                $"INNER JOIN ranked ON task.{id} = ranked.{id} WHERE task.{position} <> ranked.{rank};"
            : prefix + $"UPDATE {table} AS task SET {position} = ranked.{rank} FROM ranked " +
                $"WHERE task.{id} = ranked.{id} AND task.{position} <> ranked.{rank};";
    }
}
