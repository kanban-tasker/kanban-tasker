using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpOperationStatusReader(McpDbContext db)
{
    public async Task<McpOperationStatusRow?> ReadAsync(int profileId, string grantId, int workspaceId,
        string operation, string operationKey, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand(ReadSql, (NpgsqlConnection)db.Database.GetDbConnection())
            {
                CommandTimeout = db.Database.GetCommandTimeout() ?? 30
            };
            command.Parameters.AddWithValue(profileId);
            command.Parameters.AddWithValue(grantId);
            command.Parameters.AddWithValue(workspaceId);
            command.Parameters.AddWithValue(operation);
            command.Parameters.AddWithValue(operationKey);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            return new McpOperationStatusRow(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.GetFieldValue<DateTimeOffset>(2));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private const string ReadSql = """
        SELECT r."TaskId", r."TaskVersion", r."ResultExpiresAt"
        FROM mcp."OperationReceipts" r
        JOIN public."Tasks" t ON t."Id" = r."TaskId" AND NOT t."IsArchived"
        JOIN public."Boards" b ON b."Id" = t."BoardId" AND b."WorkspaceId" = r."WorkspaceId" AND b."ArchivedAt" IS NULL
        JOIN public."Workspaces" w ON w."Id" = b."WorkspaceId"
        WHERE r."UserProfileId" = $1 AND r."AuthorizationId" = $2 AND r."WorkspaceId" = $3
            AND r."Operation" = $4 AND r."OperationKey" = $5
            AND w."ArchivedAt" IS NULL AND w."DeletionToken" IS NULL AND w."DeletionStartedAt" IS NULL
            AND EXISTS (SELECT 1 FROM public."WorkspaceMembers" m
                WHERE m."WorkspaceId" = w."Id" AND m."UserProfileId" = $1 AND m."Role" IN ('Owner', 'Member'))
            AND EXISTS (SELECT 1 FROM public."UserProfiles" p WHERE p."Id" = $1 AND p."DeletionRequestedAt" IS NULL)
        """;
}

public sealed record McpOperationStatusRow(int TaskId, long? Version, DateTimeOffset ResultExpiresAt);
