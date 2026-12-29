using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpStorageCapacityException() : Exception("Connection storage is temporarily unavailable.")
{
    public static bool IsCapacityFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is McpStorageCapacityException || current is PostgresException
                { SqlState: "P0001", ConstraintName: "mcp_storage_capacity" })
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Serializes only module authority creation; revocation and ordinary writes do not use this gate.</summary>
internal static class McpStorageCapacity
{
    public const int MaximumTransactions = 2000;
    public const int MaximumBrowserTransactions = 5;
    public const int MaximumStoredGrants = 10000;
    public const int MaximumUserConnections = 10;

    public static async Task LockAsync(McpDbContext db, int lane, CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Authority capacity must share its creation transaction.");
        if (transaction.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
        {
            throw new InvalidOperationException("Authority creation requires read-committed isolation.");
        }

        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(1296253763, $1)",
            (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction());
        command.CommandTimeout = 2;
        command.Parameters.AddWithValue(lane);
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new McpStorageCapacityException();
        }
    }
}
