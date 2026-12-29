using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

public static class ColumnNameQueries
{
    /// <summary>Tests bounded suffix candidates in one server query under the workspace mutation lock.</summary>
    public static async Task<string?> FindAvailableAsync(KanbanDbContext db, int boardId, int columnId,
        string requested, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Column naming requires a workspace mutation transaction.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction.GetDbTransaction();
        command.CommandTimeout = db.Database.GetCommandTimeout() ?? 30;
        var values = new List<string>(1000);
        for (var index = 0; index < 1000; index++)
        {
            var suffix = index == 0 ? string.Empty : $" {index + 1}";
            var length = Math.Min(requested.Length, 120 - suffix.Length);
            if (length < requested.Length && char.IsHighSurrogate(requested[length - 1])) length--;
            AddParameter(command, $"@name{index}", DbType.String, requested[..length] + suffix);
            values.Add($"(@name{index},{index})");
        }
        AddParameter(command, "@boardId", DbType.Int32, boardId);
        AddParameter(command, "@columnId", DbType.Int32, columnId);
        var rows = string.Join(',', values);
        var sqlServer = db.Database.IsSqlServer();
        var fold = db.Database.IsSqlite() ? "kanban_paging_casefold_v1" : "UPPER";
        var collation = db.Database.IsNpgsql() ? "\"C\"" : PagingTextFunctions.Collation(db);
        var source = sqlServer
            ? $"WITH candidates AS (SELECT * FROM (VALUES {rows}) names(Name,Ordinal))"
            : $"WITH candidates(\"Name\",\"Ordinal\") AS (VALUES {rows})";
        // SQL identifiers/functions are provider constants. Every name and resource identity is parameterized.
        command.CommandText = $"""
            {source}
            SELECT {(sqlServer ? "TOP (1)" : "")} candidates."Name" FROM candidates
            WHERE NOT EXISTS (SELECT 1 FROM "Columns" existing
                WHERE existing."BoardId" = @boardId AND existing."Id" <> @columnId
                AND (existing."ColumnName" = candidates."Name"
                    OR {fold}(existing."ColumnName") COLLATE {collation} = {fold}(candidates."Name") COLLATE {collation}))
            ORDER BY candidates."Ordinal" {(sqlServer ? "" : "LIMIT 1")};
            """;
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
