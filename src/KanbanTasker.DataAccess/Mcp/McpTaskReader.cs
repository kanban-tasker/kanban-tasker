using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>Task fields and their database revision come from one PostgreSQL statement snapshot.</summary>
public sealed class McpTaskReader(McpDbContext db)
{
    public async Task<IReadOnlyList<McpTaskReadRow>> ReadAsync(int profileId, int workspaceId, int? taskId,
        string query, int afterId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(profileId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        ArgumentOutOfRangeException.ThrowIfNegative(afterId);

        if (limit is < 1 or > 101 || query.Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand(ReadSql, (NpgsqlConnection)db.Database.GetDbConnection())
            {
                CommandTimeout = db.Database.GetCommandTimeout() ?? 30
            };
            command.Parameters.AddWithValue(profileId);
            command.Parameters.AddWithValue(workspaceId);
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)taskId ?? DBNull.Value });
            command.Parameters.AddWithValue(query);
            command.Parameters.AddWithValue(afterId);
            command.Parameters.AddWithValue(limit);

            var rows = new List<McpTaskReadRow>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new McpTaskReadRow(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), ReadDate(reader, 5), ReadDate(reader, 6),
                    ReadDate(reader, 7), ReadDate(reader, 8), reader.GetInt32(9), reader.GetBoolean(10), reader.GetInt64(11)));
            }

            return rows;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static DateTimeOffset? ReadDate(NpgsqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private const string ReadSql = """
        SELECT t."Id", t."BoardId", t."Title",
            CASE WHEN $3 IS NULL THEN '' ELSE t."Description" END,
            t."Category", t."StartAt", t."DueAt", t."EndAt", t."FinishedAt",
            t."ReminderOffsetMinutes",
            (t."RecurrenceKind" <> 'None' OR t."RecurrenceSourceTaskId" IS NOT NULL), r."Version"
        FROM public."Tasks" t
        JOIN public."Boards" b ON b."Id" = t."BoardId"
        JOIN public."Workspaces" w ON w."Id" = b."WorkspaceId"
        JOIN mcp."TaskRevisions" r ON r."TaskId" = t."Id"
        WHERE b."WorkspaceId" = $2 AND b."ArchivedAt" IS NULL AND NOT t."IsArchived"
            AND w."ArchivedAt" IS NULL AND w."DeletionToken" IS NULL AND w."DeletionStartedAt" IS NULL
            AND EXISTS (SELECT 1 FROM public."WorkspaceMembers" m
                WHERE m."WorkspaceId" = w."Id" AND m."UserProfileId" = $1 AND m."Role" IN ('Owner', 'Member'))
            AND EXISTS (SELECT 1 FROM public."UserProfiles" p
                WHERE p."Id" = $1 AND p."DeletionRequestedAt" IS NULL)
            AND ($3 IS NULL OR t."Id" = $3) AND t."Id" > $5
            AND ($4 = '' OR strpos(lower(t."Title"), lower($4)) > 0)
        ORDER BY t."Id"
        LIMIT $6
        """;
}

public sealed record McpTaskReadRow(int Id, int BoardId, string Title, string Description, string Column,
    DateTimeOffset? StartAt, DateTimeOffset? DueAt, DateTimeOffset? EndAt, DateTimeOffset? FinishedAt,
    int ReminderOffsetMinutes, bool IsRecurring, long Version);
