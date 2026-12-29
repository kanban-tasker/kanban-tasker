using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>One authoritative statement; no tracked-entity or process-local authority cache.</summary>
public sealed class McpGrantStateReader(McpDbContext db)
{
    public async Task<McpGrantState?> ReadAsync(string authorizationId, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand(ReadSql, (NpgsqlConnection)db.Database.GetDbConnection())
            {
                CommandTimeout = db.Database.GetCommandTimeout() ?? 30
            };
            command.Parameters.AddWithValue(authorizationId);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            var workspaces = reader.GetFieldValue<int[]>(5);
            if (workspaces.Length > 100)
            {
                return null;
            }

            return new McpGrantState(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetFieldValue<string[]>(4),
                workspaces,
                reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetBoolean(8),
                reader.GetBoolean(9),
                reader.GetBoolean(10),
                reader.GetGuid(11)) { WritesEnabled = reader.GetBoolean(12) };
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private const string ReadSql = """
        SELECT g."AuthorizationId", g."UserProfileId", g."ClientId", g."Resource", g."Scopes",
            ARRAY(
                SELECT gw."WorkspaceId"
                FROM mcp."GrantWorkspaces" gw
                JOIN public."Workspaces" w ON w."Id" = gw."WorkspaceId"
                WHERE gw."AuthorizationId" = g."AuthorizationId"
                    AND w."ArchivedAt" IS NULL
                    AND w."DeletionToken" IS NULL
                    AND w."DeletionStartedAt" IS NULL
                    AND EXISTS (
                        SELECT 1 FROM public."WorkspaceMembers" wm
                        WHERE wm."WorkspaceId" = w."Id"
                            AND wm."UserProfileId" = g."UserProfileId" AND wm."Role" IN ('Owner', 'Member'))
                ORDER BY gw."WorkspaceId"
                LIMIT 101
            ),
            g."AbsoluteExpiresAt", g."InactivityExpiresAt",
            (g."RevokedAt" IS NULL AND a."Status" = 'valid'
                AND NOT pg_catalog.pg_is_in_recovery()
                AND r."Enabled"
                AND a."Subject" = g."UserProfileId"::text) IS TRUE,
            EXISTS (SELECT 1 FROM public."UserProfiles" p
                WHERE p."Id" = g."UserProfileId" AND p."DeletionRequestedAt" IS NULL),
            (c."ClientId" = g."ClientId") IS TRUE,
            g."RecoveryEpoch",
            (r."Enabled" AND r."WritesEnabled" AND NOT pg_catalog.pg_is_in_recovery()) IS TRUE
        FROM mcp."Grants" g
        LEFT JOIN mcp."OpenIddictAuthorizations" a ON a."Id" = g."AuthorizationId"
        LEFT JOIN mcp."OpenIddictApplications" c ON c."Id" = a."ApplicationId"
        LEFT JOIN mcp."RuntimeControl" r ON r."Id" = 1
        WHERE g."AuthorizationId" = $1
        """;
}

public sealed record McpGrantState(
    string Id,
    int UserProfileId,
    string ClientId,
    string Resource,
    string[] Scopes,
    int[] AccessibleWorkspaceIds,
    DateTimeOffset AbsoluteExpiresAt,
    DateTimeOffset InactivityExpiresAt,
    bool IsActive,
    bool IsAccountActive,
    bool IsClientActive,
    Guid RecoveryEpoch)
{
    public bool WritesEnabled { get; init; }
}
