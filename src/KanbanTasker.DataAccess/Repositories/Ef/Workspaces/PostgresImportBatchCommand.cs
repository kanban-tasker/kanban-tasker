using System.Data;
using System.Text;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace KanbanTasker.DataAccess.Repositories.Ef;

/// <summary>Bounded provider transport shared by the five explicit import shapes.</summary>
internal static class PostgresImportBatchCommand
{
    private const int MaximumRows = 200;
    private const int MaximumParameters = 10_000;

    internal static async Task<IReadOnlyList<ImportedRowId>> InsertAsync<T>(KanbanDbContext db,
        IReadOnlyList<T> rows, ImportInsertShape<T> shape, CancellationToken token) where T : class, IWorkspaceImportRow
    {
        var session = RequireSession(db);
        ArgumentNullException.ThrowIfNull(rows);
        var sourceIds = new HashSet<int>();
        foreach (var row in rows)
        {
            if (row is null || !sourceIds.Add(row.SourceId))
                throw new ArgumentException("Every imported row requires a unique source identity.", nameof(rows));
        }
        var batchSize = Math.Min(MaximumRows, MaximumParameters / (shape.Columns.Count + 1));
        if (batchSize <= 0) throw new InvalidOperationException("Import shape exceeds the parameter budget.");
        var result = new List<ImportedRowId>(Math.Min(rows.Count, batchSize));
        foreach (var batch in rows.Chunk(batchSize))
        {
            token.ThrowIfCancellationRequested();
            var identities = await AllocateIdentitiesAsync(session, shape.Table, batch.Length, token);
            await using var command = CreateCommand(session);
            command.CommandText = BuildInsert(command, batch, identities, shape);
            if (await command.ExecuteNonQueryAsync(token) != batch.Length)
                throw new InvalidOperationException("Imported row count differs from the accepted batch.");
            for (var index = 0; index < batch.Length; index++)
                result.Add(new(batch[index].SourceId, identities[index]));
        }
        return result;
    }

    internal static async Task SetRecurrenceAsync(KanbanDbContext db, IReadOnlyList<ImportedRecurrenceLink> links,
        string table, string field, CancellationToken token)
    {
        var session = RequireSession(db);
        ArgumentNullException.ThrowIfNull(links);
        if ((table, field) is not (("Tasks", "RecurrenceSourceTaskId") or ("ListItems", "RecurrenceSourceItemId")))
            throw new InvalidOperationException("Unsupported recurrence mapping.");
        var ids = new HashSet<int>();
        foreach (var link in links)
        {
            if (link is null || link.DatabaseId <= 0 || link.SourceDatabaseId <= 0 || !ids.Add(link.DatabaseId))
                throw new ArgumentException("Recurrence mapping requires unique persisted target identities.", nameof(links));
        }
        foreach (var batch in links.Chunk(MaximumRows))
        {
            token.ThrowIfCancellationRequested();
            await using var command = CreateCommand(session);
            var tuples = new List<string>(batch.Length);
            for (var index = 0; index < batch.Length; index++)
            {
                AddParameter(command, "id" + index, NpgsqlDbType.Integer, batch[index].DatabaseId);
                AddParameter(command, "source" + index, NpgsqlDbType.Integer, batch[index].SourceDatabaseId);
                tuples.Add($"(@id{index},@source{index})");
            }
            command.CommandText = $"UPDATE \"{table}\" target SET \"{field}\"=links.source "
                + $"FROM (VALUES {string.Join(',', tuples)}) AS links(id,source) WHERE target.\"Id\"=links.id;";
            if (await command.ExecuteNonQueryAsync(token) != batch.Length)
                throw new InvalidOperationException("Recurrence target count differs from the accepted mapping.");
        }
    }

    private static async Task<int[]> AllocateIdentitiesAsync(Session session, string table, int count, CancellationToken token)
    {
        await using var command = CreateCommand(session);
        // Sequence allocation is explicitly paired with source ordinals. Never
        // correlate INSERT RETURNING rows by incidental provider result order.
        command.CommandText = """
            SELECT source.ordinal,
              nextval(pg_get_serial_sequence(format('%I.%I',current_schema(),@table),'Id'))::integer
            FROM generate_series(0,@count-1) AS source(ordinal)
            WHERE EXISTS (
              SELECT 1 FROM pg_attribute attribute
              JOIN pg_class relation ON relation.oid=attribute.attrelid
              JOIN pg_namespace namespace ON namespace.oid=relation.relnamespace
              WHERE namespace.nspname=current_schema() AND relation.relname=@table
                AND attribute.attname='Id' AND attribute.attidentity='d');
            """;
        AddParameter(command, "table", NpgsqlDbType.Text, table);
        AddParameter(command, "count", NpgsqlDbType.Integer, count);
        var identities = new int[count];
        var unique = new HashSet<int>();
        await using var reader = await command.ExecuteReaderAsync(token);
        var received = 0;
        while (await reader.ReadAsync(token))
        {
            var ordinal = reader.GetInt32(0);
            var identity = reader.GetInt32(1);
            if (ordinal < 0 || ordinal >= count || identities[ordinal] != 0 || identity <= 0 || !unique.Add(identity))
                throw new InvalidOperationException("Database identity allocation cannot be correlated safely.");
            identities[ordinal] = identity;
            received++;
        }
        if (received != count)
            throw new InvalidOperationException("Import requires the mapped database-owned by-default identity sequence.");
        return identities;
    }

    private static string BuildInsert<T>(NpgsqlCommand command, IReadOnlyList<T> rows, IReadOnlyList<int> identities,
        ImportInsertShape<T> shape)
    {
        var sql = new StringBuilder($"INSERT INTO \"{shape.Table}\" (\"Id\",");
        sql.AppendJoin(',', shape.Columns.Select(column => '"' + column.Name + '"'));
        sql.Append(") VALUES ");
        for (var index = 0; index < rows.Count; index++)
        {
            if (index > 0) sql.Append(',');
            sql.Append($"(@id{index}");
            AddParameter(command, "id" + index, NpgsqlDbType.Integer, identities[index]);
            for (var columnIndex = 0; columnIndex < shape.Columns.Count; columnIndex++)
            {
                var column = shape.Columns[columnIndex];
                var parameter = $"p{index}_{columnIndex}";
                sql.Append(",@").Append(parameter);
                AddParameter(command, parameter, column.Type, column.Value(rows[index]));
            }
            sql.Append(')');
        }
        return sql.Append(';').ToString();
    }

    private static void AddParameter(NpgsqlCommand command, string name, NpgsqlDbType type, object? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, type)
        {
            Value = value is DateTimeOffset timestamp ? timestamp.ToUniversalTime() : value ?? DBNull.Value
        });

    private static Session RequireSession(KanbanDbContext db)
    {
        if (!db.Database.IsNpgsql() || db.Database.GetDbConnection() is not NpgsqlConnection connection
            || db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction transaction
            || connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Import batching requires the caller's active PostgreSQL transaction.");
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Persist tracked changes through SaveChanges before a batch phase.");
        return new(connection, transaction, db.Database.GetCommandTimeout() ?? connection.CommandTimeout);
    }

    private static NpgsqlCommand CreateCommand(Session session) => new()
    {
        Connection = session.Connection,
        Transaction = session.Transaction,
        CommandTimeout = session.CommandTimeout
    };

    private sealed record Session(NpgsqlConnection Connection, NpgsqlTransaction Transaction, int CommandTimeout);
}
