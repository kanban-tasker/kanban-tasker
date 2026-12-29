using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

internal static class TagSelectionQueries
{
    internal sealed record Match(string Name, int? Id);

    internal static async Task<IReadOnlyList<Match>> ReadAsync(KanbanDbContext db, int workspaceId,
        IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        if (names.Count == 0) return [];
        if (names.Count > 1000 || names.Sum(name => name.Length) + names.Count - 1 > 2000)
            throw new ArgumentException("Selected tag text exceeds its bounded storage contract.", nameof(names));
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandTimeout = db.Database.GetCommandTimeout() ?? 10;
            var values = new List<string>(names.Count);
            for (var index = 0; index < names.Count; index++)
            {
                AddParameter(command, $"@name{index}", DbType.String, names[index]);
                values.Add($"(@name{index},{index})");
            }
            AddParameter(command, "@workspaceId", DbType.Int32, workspaceId);
            var rows = string.Join(',', values);
            var source = db.Database.IsSqlServer()
                ? $"WITH candidates AS (SELECT * FROM (VALUES {rows}) names(Name,Ordinal))"
                : $"WITH candidates(\"Name\",\"Ordinal\") AS (VALUES {rows})";
            var fold = db.Database.IsSqlite() ? "kanban_paging_casefold_v1" : "UPPER";
            var collation = db.Database.IsNpgsql() ? "\"C\"" : PagingTextFunctions.Collation(db);
            // Provider identifiers are constants. Names and workspace are parameters;
            // database folding is applied to both sides, independent of device locale.
            command.CommandText = $"""
                {source}
                SELECT candidates."Name", MIN(tags."Id") FROM candidates
                LEFT JOIN "Tags" tags ON tags."WorkspaceId" = @workspaceId
                    AND {fold}(tags."Name") COLLATE {collation} = {fold}(candidates."Name") COLLATE {collation}
                GROUP BY candidates."Ordinal", candidates."Name" ORDER BY candidates."Ordinal";
                """;
            var result = new List<Match>(names.Count);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                result.Add(new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1)));
            return result;
        }
        finally { await db.Database.CloseConnectionAsync(); }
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
