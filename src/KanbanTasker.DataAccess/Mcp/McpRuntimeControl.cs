using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpRuntimeControlEntity
{
    public int Id { get; set; }
    public bool Enabled { get; set; }
    public bool WritesEnabled { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record McpRuntimeControlSnapshot(bool Enabled, bool WritesEnabled, long Revision);

public enum McpRuntimeChange
{
    DisableAll,
    DisableWrites,
    ResumeReadOnly,
    ResumeWrites
}

/// <summary>Authoritative module-only fleet control. No positive cache or separate connection pool.</summary>
public sealed class McpRuntimeControlStore(McpDbContext db)
{
    public Task<McpRuntimeControlSnapshot?> ReadAsync(CancellationToken cancellationToken)
        => ExecuteAsync("""
            SELECT "Enabled", "WritesEnabled", "Revision" FROM mcp."RuntimeControl"
            WHERE "Id" = 1 AND NOT pg_catalog.pg_is_in_recovery()
            """, null, cancellationToken);

    public Task<McpRuntimeControlSnapshot?> ChangeAsync(McpRuntimeChange change, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(change))
        {
            throw new ArgumentOutOfRangeException(nameof(change));
        }

        return ExecuteAsync("""
            UPDATE mcp."RuntimeControl"
            SET "Enabled" = CASE WHEN $1 THEN "Enabled" ELSE $2 END,
                "WritesEnabled" = $3, "Revision" = "Revision" + 1, "UpdatedAt" = CURRENT_TIMESTAMP
            WHERE "Id" = 1
            RETURNING "Enabled", "WritesEnabled", "Revision"
            """, change, cancellationToken);
    }

    private async Task<McpRuntimeControlSnapshot?> ExecuteAsync(string sql, McpRuntimeChange? change,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        await db.Database.OpenConnectionAsync(deadline.Token);
        try
        {
            await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection(),
                (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction()) { CommandTimeout = 2 };
            if (change is { } value)
            {
                command.Parameters.AddWithValue(value == McpRuntimeChange.DisableWrites);
                command.Parameters.AddWithValue(value is McpRuntimeChange.ResumeReadOnly or McpRuntimeChange.ResumeWrites);
                command.Parameters.AddWithValue(value == McpRuntimeChange.ResumeWrites);
            }

            await using var reader = await command.ExecuteReaderAsync(deadline.Token);
            return await reader.ReadAsync(deadline.Token)
                ? new(reader.GetBoolean(0), reader.GetBoolean(1), reader.GetInt64(2))
                : null;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
