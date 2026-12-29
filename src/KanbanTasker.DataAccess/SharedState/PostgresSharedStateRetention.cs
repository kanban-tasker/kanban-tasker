using Npgsql;

namespace KanbanTasker.DataAccess.SharedState;

public sealed class PostgresSharedStateRetention(PostgresSharedStateConnection connection,
    PostgresSharedStateOptions options, string environment)
{
    private static readonly string[] Tables = ["SharedRateLimitCounters", "BillingReadCacheEntries", "IdentityTokenCacheEntries"];

    public async Task CleanupAsync(CancellationToken cancellationToken)
    {
        for (var batch = 0; batch < 4; batch++)
        {
            var removed = await RemoveBatchAsync(Tables[batch % Tables.Length], cancellationToken);
            if (removed == 0 && batch == 3) return;
        }
    }

    private Task<int> RemoveBatchAsync(string table, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(async (database, token) =>
        {
            if (table == "SharedRateLimitCounters")
                return await RemoveCountersAsync(database, token);
            var expiry = table == "BillingReadCacheEntries" ? "coalesce(expires_at,lease_at)" : "expires_at";
            await using var command = PostgresSharedStateConnection.CreateAsyncCommand($"""
                DELETE FROM shared_state."{table}" WHERE ctid IN
                    (SELECT ctid FROM shared_state."{table}" WHERE environment=@environment AND deployment=@deployment
                        AND {expiry}<=clock_timestamp() ORDER BY {expiry} LIMIT 500 FOR UPDATE SKIP LOCKED)
                """, database);
            command.Parameters.AddWithValue("environment", environment);
            command.Parameters.AddWithValue("deployment", options.Deployment);
            return await command.ExecuteNonQueryAsync(token);
        }, cancellationToken);

    private async Task<int> RemoveCountersAsync(NpgsqlConnection database, CancellationToken cancellationToken)
    {
        await using var command = PostgresSharedStateConnection.CreateAsyncCommand("SELECT shared_state.rate_cleanup(@environment,@deployment,500)", database);
        command.Parameters.AddWithValue("environment", environment);
        command.Parameters.AddWithValue("deployment", options.EffectiveRateLimitDeployment);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
