using System.Security.Cryptography;
using System.Text;
using Npgsql;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.SharedState;

public sealed class PostgresBillingReadStore(PostgresSharedStateConnection connection,
    PostgresSharedStateOptions options, string environment) : ISharedBillingReadRepository
{
    public Task<byte[]?> ReadFreshAsync(string key, CancellationToken cancellationToken) =>
        ExecuteAsync(async (database, token) =>
        {
            await using var command = KeyCommand(database, """
                SELECT octet_length(payload),
                    CASE WHEN octet_length(payload) BETWEEN 1 AND @maximum THEN payload END
                FROM shared_state."BillingReadCacheEntries"
                WHERE environment=@environment AND deployment=@deployment AND digest=@digest
                    AND expires_at>clock_timestamp()
                """, key);
            command.Parameters.AddWithValue("maximum", options.MaximumBillingPayloadBytes);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return null;

            var length = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
            if (length < 1 || length > options.MaximumBillingPayloadBytes || reader.IsDBNull(1))
                throw new InvalidOperationException("The shared Billing cache returned an invalid payload.");

            return reader.GetFieldValue<byte[]>(1);
        }, cancellationToken);

    public Task<SharedBillingReadEntry> ReadOrClaimAsync(string key, Guid owner, TimeSpan lease, bool forceRefresh,
        CancellationToken cancellationToken) => ExecuteAsync(async (database, token) =>
    {
        await using var command = Command(database, """
            SELECT state,value FROM shared_state.billing_read(@environment,@deployment,@digest,@owner,@lease,@force,@maximum)
            """, key, owner);
        command.Parameters.AddWithValue("lease", Milliseconds(lease, 300_000));
        command.Parameters.AddWithValue("force", forceRefresh);
        command.Parameters.AddWithValue("maximum", options.MaximumBillingPayloadBytes);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidOperationException("Missing shared Billing result.");
        return new SharedBillingReadEntry(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<byte[]>(1));
    }, cancellationToken);

    public Task<bool> PublishAsync(string key, Guid owner, byte[] value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        if (value.Length is 0 || value.Length > options.MaximumBillingPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(value));
        return ExecuteAsync(async (database, token) =>
        {
            await using var command = Command(database, """
                SELECT shared_state.billing_publish(@environment,@deployment,@digest,@owner,@payload,@ttl)
                """, key, owner);
            command.Parameters.AddWithValue("payload", value);
            command.Parameters.AddWithValue("ttl", Milliseconds(ttl, 3_600_000));
            return await command.ExecuteScalarAsync(token) is true;
        }, cancellationToken);
    }

    public Task<bool> AbandonAsync(string key, Guid owner, CancellationToken cancellationToken) =>
        ExecuteAsync(async (database, token) =>
        {
            await using var command = Command(database, """
                SELECT shared_state.billing_abandon(@environment,@deployment,@digest,@owner)
                """, key, owner);
            return await command.ExecuteScalarAsync(token) is true;
        }, cancellationToken);

    private Task<T> ExecuteAsync<T>(Func<NpgsqlConnection, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken) => PostgresBillingStoreExecution.ExecuteAsync(
            token => connection.ExecuteAsync(operation, token), cancellationToken);

    private NpgsqlCommand Command(NpgsqlConnection database, string sql, string key, Guid owner)
    {
        if (owner == Guid.Empty)
            throw new ArgumentException("A fresh refill owner is required.", nameof(owner));

        var command = KeyCommand(database, sql, key);
        command.Parameters.AddWithValue("owner", owner);
        return command;
    }

    private NpgsqlCommand KeyCommand(NpgsqlConnection database, string sql, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 2048)
            throw new ArgumentException("A bounded cache key is required.", nameof(key));

        var command = PostgresSharedStateConnection.CreateAsyncCommand(sql, database);
        command.Parameters.AddWithValue("environment", environment);
        command.Parameters.AddWithValue("deployment", options.Deployment);
        command.Parameters.AddWithValue("digest", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
        return command;
    }

    private static long Milliseconds(TimeSpan duration, long maximum) => duration.TotalMilliseconds is >= 1 && duration.TotalMilliseconds <= maximum
        ? (long)Math.Ceiling(duration.TotalMilliseconds) : throw new ArgumentOutOfRangeException(nameof(duration));
}
