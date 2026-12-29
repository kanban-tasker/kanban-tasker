using System.Data;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Resolves only returned tag references, without changing catalog or product data.</summary>
public static class TagDisplayProjection
{
    private sealed record Reference(int WorkspaceId, string Name, int Ordinal);

    public static async Task<TaskDto> PopulateAsync(KanbanDbContext db, int workspaceId,
        TaskDto task, CancellationToken cancellationToken)
    {
        task.TagDisplay = await ReadAsync(db, workspaceId, task.Tags, cancellationToken);
        return task;
    }

    public static async Task<TaskListItemDto> PopulateAsync(KanbanDbContext db, int workspaceId,
        TaskListItemDto item, CancellationToken cancellationToken)
    {
        item.TagDisplay = await ReadAsync(db, workspaceId, item.Tags, cancellationToken);
        return item;
    }

    public static Task<IReadOnlyList<TagDisplayDto>> ReadAsync(KanbanDbContext db, int workspaceId,
        string tags, CancellationToken cancellationToken) =>
        ReadReferencesAsync(db, References(workspaceId, tags), cancellationToken);

    public static Task<IReadOnlyList<TagDisplayDto>?> ReadPageAsync<T>(KanbanDbContext db, int workspaceId,
        IReadOnlyList<T> items, CancellationToken cancellationToken)
    {
        if (!Supports<T>())
        {
            return Task.FromResult<IReadOnlyList<TagDisplayDto>?>(null);
        }

        return ReadSupportedPageAsync(db, workspaceId, items, cancellationToken);
    }

    private static bool Supports<T>() => typeof(T) == typeof(TaskSummaryDto) ||
        typeof(TaskDto).IsAssignableFrom(typeof(T)) || typeof(TaskListItemDto).IsAssignableFrom(typeof(T)) ||
        typeof(T) == typeof(TaskMetadataDto) || typeof(T) == typeof(ScheduleOccurrenceDto) ||
        typeof(T) == typeof(ListItemTagGroup);

    private static async Task<IReadOnlyList<TagDisplayDto>?> ReadSupportedPageAsync<T>(KanbanDbContext db,
        int workspaceId, IReadOnlyList<T> items, CancellationToken cancellationToken)
    {
        return await ReadRowsAsync(db, workspaceId, items.Cast<object>().ToArray(), cancellationToken);
    }

    public static IReadOnlyList<TagDisplayDto> Select(IReadOnlyList<TagDisplayDto> display, int workspaceId, string tags)
    {
        var names = References(workspaceId, tags).Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        return display.Where(entry => entry.WorkspaceId == workspaceId && names.Contains(entry.RawName)).ToArray();
    }

    public static Task<IReadOnlyList<TagDisplayDto>> ReadRowsAsync(KanbanDbContext db, int workspaceId,
        IReadOnlyList<object> items, CancellationToken cancellationToken)
    {
        var references = items.SelectMany(item => item switch
        {
            AgendaTaskDto task => References(task.WorkspaceId, task.Tags),
            AgendaListItemDto itemDto => References(itemDto.WorkspaceId, itemDto.Tags),
            TaskDto task => References(workspaceId, task.Tags),
            TaskSummaryDto task => References(workspaceId, task.Tags),
            TaskListItemDto itemDto => References(workspaceId, itemDto.Tags),
            TaskMetadataDto task => References(workspaceId, task.Tags),
            ScheduleOccurrenceDto occurrence => References(occurrence.WorkspaceId, occurrence.Tags),
            ListItemTagGroup { IsUntagged: false } group => References(workspaceId, group.DisplayValue),
            _ => []
        });

        return ReadReferencesAsync(db, references, cancellationToken);
    }

    private static IEnumerable<Reference> References(int workspaceId, string tags) =>
        tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => new Reference(workspaceId, name, 0));

    private static async Task<IReadOnlyList<TagDisplayDto>> ReadReferencesAsync(KanbanDbContext db,
        IEnumerable<Reference> references, CancellationToken cancellationToken)
    {
        var distinct = references.DistinctBy(item => (item.WorkspaceId, item.Name))
            .Select((item, index) => item with { Ordinal = index }).ToArray();

        if (distinct.Length == 0)
        {
            return [];
        }

        await db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandTimeout = db.Database.GetCommandTimeout() ?? 10;
            command.CommandText = Query(db);

            var parameter = command.CreateParameter();
            parameter.ParameterName = "@references";
            parameter.DbType = DbType.String;
            parameter.Value = JsonSerializer.Serialize(distinct);
            command.Parameters.Add(parameter);

            var result = new List<TagDisplayDto>(distinct.Length);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                var rawName = reader.GetString(1);
                result.Add(new(reader.GetInt32(0), rawName,
                    reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    reader.IsDBNull(3) ? rawName : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4)));
            }

            return result;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static string Query(KanbanDbContext db)
    {
        // One structured parameter avoids provider parameter-count limits for dense pages.
        var source = db.Database.IsNpgsql()
            ? "SELECT * FROM jsonb_to_recordset(CAST(@references AS jsonb)) AS rows(\"WorkspaceId\" integer,\"Name\" text,\"Ordinal\" integer)"
            : db.Database.IsSqlServer()
                ? "SELECT * FROM OPENJSON(@references) WITH (\"WorkspaceId\" int '$.WorkspaceId',\"Name\" nvarchar(max) '$.Name',\"Ordinal\" int '$.Ordinal')"
                : "SELECT CAST(json_extract(value,'$.WorkspaceId') AS INTEGER) AS \"WorkspaceId\", json_extract(value,'$.Name') AS \"Name\", CAST(json_extract(value,'$.Ordinal') AS INTEGER) AS \"Ordinal\" FROM json_each(@references)";
        var fold = db.Database.IsSqlite() ? "kanban_paging_casefold_v1" : "UPPER";
        var collation = db.Database.IsNpgsql() ? "\"C\"" : PagingTextFunctions.Collation(db);
        // SQLite otherwise re-evaluates the managed folding function for every
        // reference/catalog pair. Materialize once per authorized workspace and
        // let its automatic index join the computed names without changing matching.
        var catalog = db.Database.IsSqlite() ? $"""
            catalog AS MATERIALIZED (
                SELECT tags."Id", tags."WorkspaceId", {fold}(tags."Name") COLLATE {collation} AS "MatchName"
                FROM "Tags" tags
                JOIN (SELECT DISTINCT "WorkspaceId" FROM candidates) owners ON owners."WorkspaceId" = tags."WorkspaceId"
            ),
            """ : string.Empty;
        var tagSource = db.Database.IsSqlite() ? "catalog" : "\"Tags\"";
        var matchName = db.Database.IsSqlite() ? "tags.\"MatchName\"" : $"{fold}(tags.\"Name\") COLLATE {collation}";

        return $"""
            WITH candidates AS ({source}), {catalog} matches AS (
                SELECT candidates."WorkspaceId", candidates."Name", candidates."Ordinal", MIN(tags."Id") AS "TagId"
                FROM candidates LEFT JOIN {tagSource} tags
                    ON tags."WorkspaceId" = candidates."WorkspaceId"
                    AND {matchName} = {fold}(candidates."Name") COLLATE {collation}
                GROUP BY candidates."WorkspaceId", candidates."Name", candidates."Ordinal"
            )
            SELECT matches."WorkspaceId", matches."Name", tags."Id", tags."Name", tags."ColorHex"
            FROM matches LEFT JOIN "Tags" tags ON tags."Id" = matches."TagId"
            ORDER BY matches."Ordinal";
            """;
    }
}
