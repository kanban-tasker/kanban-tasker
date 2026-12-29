using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>
/// Enlists module bookkeeping in the existing task transaction. It never creates a
/// second context, starts a transaction, commits, or changes ordinary save contracts.
/// </summary>
public sealed class McpMutationTransaction(KanbanDbContext db)
{
    public async Task<McpReceiptRead> ReadReceiptAsync(McpOperationIdentity operation,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = Command("""
            SELECT "RequestHash", "TaskId", "TaskVersion", "ResultExpiresAt"
            FROM mcp."OperationReceipts"
            WHERE "UserProfileId" = $1 AND "AuthorizationId" = $2 AND "WorkspaceId" = $3
                AND "Operation" = $4 AND "OperationKey" = $5
            """);
        AddIdentity(command, operation);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new(McpReceiptState.Missing, null, null);
        }

        var taskId = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1);
        var version = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2);
        if (!CryptographicOperations.FixedTimeEquals(reader.GetFieldValue<byte[]>(0), operation.RequestHash))
        {
            return new(McpReceiptState.Conflict, taskId, version);
        }

        if (reader.GetFieldValue<DateTimeOffset>(3) <= now || reader.IsDBNull(1) || reader.IsDBNull(2))
        {
            return new(McpReceiptState.Expired, taskId, version);
        }

        return new(McpReceiptState.Matched, taskId, version);
    }

    public async Task<long?> LockTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        await using (var command = Command("""
            SELECT t."Id" FROM public."Tasks" t
            JOIN public."Boards" b ON b."Id" = t."BoardId"
            WHERE t."Id" = $1 AND b."WorkspaceId" = $2
                AND b."ArchivedAt" IS NULL AND NOT t."IsArchived"
            FOR UPDATE OF t
            """))
        {
            command.Parameters.AddWithValue(taskId);
            command.Parameters.AddWithValue(workspaceId);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                return null;
            }
        }

        // A separate statement after acquiring the row lock sees the revision of a
        // writer that committed while this transaction was waiting for that lock.
        return await ReadVersionAsync(taskId, cancellationToken);
    }

    public async Task<long> ReadVersionAsync(int taskId, CancellationToken cancellationToken)
    {
        await using var command = Command("SELECT \"Version\" FROM mcp.\"TaskRevisions\" WHERE \"TaskId\" = $1");
        command.Parameters.AddWithValue(taskId);

        return await command.ExecuteScalarAsync(cancellationToken) is long version
            ? version
            : throw new InvalidOperationException("The task revision is unavailable.");
    }

    public async Task<long> WriteReceiptAsync(McpOperationIdentity operation, int taskId,
        DateTimeOffset committedAt, DateTimeOffset grantExpiresAt, CancellationToken cancellationToken)
    {
        await using var command = Command("""
            INSERT INTO mcp."OperationReceipts"
                ("UserProfileId", "AuthorizationId", "WorkspaceId", "Operation", "OperationKey",
                 "RequestHash", "TaskId", "TaskVersion", "CommittedAt", "ResultExpiresAt", "MarkerExpiresAt")
            SELECT $1, $2, $3, $4, $5, $6, $7, r."Version", $8, $9, $10
            FROM mcp."TaskRevisions" r WHERE r."TaskId" = $7
            RETURNING "TaskVersion"
            """);
        AddIdentity(command, operation);
        command.Parameters.AddWithValue(operation.RequestHash);
        command.Parameters.AddWithValue(taskId);
        command.Parameters.AddWithValue(committedAt);
        command.Parameters.AddWithValue(committedAt.AddDays(7));
        command.Parameters.AddWithValue(grantExpiresAt.AddSeconds(McpReceiptRetention.TokenSafetyMarginSeconds));

        // The task mutation and its revision trigger have already completed in this
        // transaction. Return exactly the revision persisted in the replay receipt.
        return await command.ExecuteScalarAsync(cancellationToken) is long version
            ? version
            : throw new InvalidOperationException("The task revision is unavailable.");
    }

    private NpgsqlCommand Command(string sql)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is not { } transaction)
        {
            throw new InvalidOperationException("MCP writes require the existing PostgreSQL task mutation transaction.");
        }

        return new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction)transaction.GetDbTransaction())
        {
            CommandTimeout = db.Database.GetCommandTimeout() ?? 30
        };
    }

    private static void AddIdentity(NpgsqlCommand command, McpOperationIdentity operation)
    {
        command.Parameters.AddWithValue(operation.UserProfileId);
        command.Parameters.AddWithValue(operation.AuthorizationId);
        command.Parameters.AddWithValue(operation.WorkspaceId);
        command.Parameters.AddWithValue(operation.Operation);
        command.Parameters.AddWithValue(operation.OperationKey);
    }
}

public sealed record McpOperationIdentity(int UserProfileId, string AuthorizationId, int WorkspaceId,
    string Operation, string OperationKey, byte[] RequestHash);

public enum McpReceiptState
{
    Missing,
    Matched,
    Conflict,
    Expired
}

public sealed record McpReceiptRead(McpReceiptState State, int? TaskId, long? Version);
