using Npgsql;
using NpgsqlTypes;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.SharedState;

/// <summary>Stores already encrypted MSAL bytes; expiry extension is atomic and cannot resurrect expired entries.</summary>
public sealed class PostgresIdentityTokenStore(PostgresSharedStateConnection connection,
    PostgresSharedStateOptions options, string environment) : IIdentityTokenRepository
{
    private const string ReadSql = """
        SELECT shared_state.identity_read(@environment,@deployment,@digest)
        """;

    private const string WriteSql = """
        WITH stamp AS (SELECT clock_timestamp() AS now), deadline AS
            (SELECT least(@absolute,now+@relative*interval '1 millisecond') AS absolute,now FROM stamp)
        INSERT INTO shared_state."IdentityTokenCacheEntries"
            (environment,deployment,digest,payload,expires_at,absolute_at,sliding_ms)
            SELECT @environment,@deployment,@digest,@payload,
                least(absolute,now+@sliding*interval '1 millisecond'),absolute,@sliding FROM deadline
            ON CONFLICT (environment,deployment,digest) DO UPDATE SET payload=EXCLUDED.payload,
                expires_at=EXCLUDED.expires_at,absolute_at=EXCLUDED.absolute_at,sliding_ms=EXCLUDED.sliding_ms
        """;

    private const string RemoveSql = """
        DELETE FROM shared_state."IdentityTokenCacheEntries"
            WHERE environment=@environment AND deployment=@deployment AND digest=@digest
        """;

    public byte[]? Get(string key) => connection.Execute(database =>
    {
        using var command = Command(database, ReadSql, key);
        return command.ExecuteScalar() as byte[];
    });

    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => connection.ExecuteAsync(async (database, token) =>
    {
        await using var command = Command(database, ReadSql, key, asynchronous: true);
        return await command.ExecuteScalarAsync(token) as byte[];
    }, cancellationToken);

    public void Set(string key, byte[] value, SharedTokenExpiration expiration) => connection.Execute(database =>
    {
        using var command = WriteCommand(database, key, value, expiration);
        return command.ExecuteNonQuery();
    });

    public Task SetAsync(string key, byte[] value, SharedTokenExpiration expiration, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(async (database, token) =>
        {
            await using var command = WriteCommand(database, key, value, expiration, asynchronous: true);
            return await command.ExecuteNonQueryAsync(token);
        }, cancellationToken);

    public void Remove(string key) => connection.Execute(database =>
    {
        using var command = Command(database, RemoveSql, key);
        return command.ExecuteNonQuery();
    });

    public Task RemoveAsync(string key, CancellationToken cancellationToken) => connection.ExecuteAsync(async (database, token) =>
    {
        await using var command = Command(database, RemoveSql, key, asynchronous: true);
        return await command.ExecuteNonQueryAsync(token);
    }, cancellationToken);

    private NpgsqlCommand WriteCommand(NpgsqlConnection database, string key, byte[] value, SharedTokenExpiration expiration,
        bool asynchronous = false)
    {
        if (value.Length > options.MaximumIdentityPayloadBytes) throw new ArgumentOutOfRangeException(nameof(value));
        var command = Command(database, WriteSql, key, asynchronous);
        command.Parameters.AddWithValue("payload", value);
        command.Parameters.AddWithValue("absolute", NpgsqlDbType.TimestampTz, (object?)expiration.AbsoluteUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("relative", NpgsqlDbType.Bigint, (object?)expiration.AbsoluteRelativeMilliseconds ?? DBNull.Value);
        command.Parameters.AddWithValue("sliding", NpgsqlDbType.Bigint, (object?)expiration.SlidingMilliseconds ?? DBNull.Value);
        return command;
    }

    private NpgsqlCommand Command(NpgsqlConnection database, string sql, string key, bool asynchronous = false)
    {
        var command = asynchronous
            ? PostgresSharedStateConnection.CreateAsyncCommand(sql, database)
            : new NpgsqlCommand(sql, database);
        command.Parameters.AddWithValue("environment", environment);
        command.Parameters.AddWithValue("deployment", options.Deployment);
        command.Parameters.AddWithValue("digest", key);
        return command;
    }
}
