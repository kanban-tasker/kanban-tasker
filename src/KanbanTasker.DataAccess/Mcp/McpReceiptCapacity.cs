using Npgsql;
using NpgsqlTypes;

namespace KanbanTasker.DataAccess.Mcp;

public sealed record McpReceiptBudget(long Used, long Maximum)
{
    public int AlertThreshold => Used >= Maximum ? 100 :
        Used >= Maximum * 0.90m ? 90 : Used >= Maximum * 0.75m ? 75 : 0;
}

public sealed class McpReceiptCapacity(NpgsqlDataSource source)
{
    public async Task<(McpReceiptBudget Budget, int Pruned)?> SweepAsync(CancellationToken cancellationToken)
    {
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Nonblocking, transaction-scoped ownership across all workers for this database.
        await using var claim = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(1296253763, 7351)", connection, transaction);
        if (await claim.ExecuteScalarAsync(cancellationToken) is not true) return null;

        await using var limits = new NpgsqlCommand("SET LOCAL lock_timeout = '100ms'", connection, transaction);
        await limits.ExecuteNonQueryAsync(cancellationToken);
        await using var prune = new NpgsqlCommand(McpMaintenanceStore.PruneMarkers, connection, transaction);
        // The same grant/credential horizon as the explicit operator prune. Use the database clock.
        prune.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = DBNull.Value });
        prune.Parameters.AddWithValue(256);
        var pruned = await prune.ExecuteNonQueryAsync(cancellationToken);
        await using var read = new NpgsqlCommand("""
            SELECT "Used", "Maximum" FROM mcp."StorageBudgets" WHERE "Name" = 'receipts'
            """, connection, transaction);
        McpReceiptBudget budget;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Missing MCP receipt budget.");
            budget = new(reader.GetInt64(0), reader.GetInt64(1));
        }
        await transaction.CommitAsync(cancellationToken);
        return (budget, pruned);
    }
}
