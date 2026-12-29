using Npgsql;
using System.Data;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.SharedState;

public sealed class PostgresRateLimitStore(PostgresSharedStateConnection connection,
    PostgresSharedStateOptions options, string environment) : ISharedRateLimitRepository
{
    internal const string PreparationSql = """
        WITH moment AS MATERIALIZED (SELECT clock_timestamp() AS stamp),
        inspected AS MATERIALIZED (
            SELECT policy.name,policy.allowance,policy.duration,shard.number,
                marker.format=1
                AND marker.fingerprint=policy.allowance || ':' || policy.duration || ':' || @capacity || ':' || @recovery
                AND marker.capacity=@capacity AND marker.recovery_ms=@recovery
                AND marker.server_started_at=pg_postmaster_start_time()
                AND marker.clock_at<=moment.stamp AND marker.ready_at<=moment.stamp AND NOT marker.damaged
                AND marker.occupied=(SELECT count(*) FROM (
                    SELECT 1 FROM shared_state."SharedRateLimitCounters" AS counter
                    WHERE counter.environment=@environment AND counter.deployment=@deployment
                        AND counter.policy=policy.name AND counter.shard=shard.number LIMIT @capacity+1
                ) AS bounded) AS healthy
            FROM unnest(@names,@limits,@windows) AS policy(name,allowance,duration)
            CROSS JOIN generate_series(0,63) AS shard(number)
            CROSS JOIN moment
            LEFT JOIN shared_state."SharedRateLimitPartitions" AS marker
                ON marker.environment=@environment AND marker.deployment=@deployment
                    AND marker.policy=policy.name AND marker.shard=shard.number
        )
        SELECT bool_and(CASE WHEN healthy THEN true ELSE (
            SELECT result.outcome=0 FROM shared_state.rate_acquire(@environment,@deployment,name,number,
                '',allowance,duration,@capacity,@recovery,true) AS result
        ) END) FROM inspected
        """;

    public Task<SharedRateLimitResult> AcquireAsync(SharedRateLimitPolicy policy, int shard, string digest,
        long recoveryMilliseconds, CancellationToken cancellationToken) =>
        connection.ExecuteRateAdmissionAsync((database, token) => PostgresRateLimitLockRetry.ExecuteAsync(async () =>
        {
            try
            {
                await using var command = PostgresSharedStateConnection.CreateAsyncCommand("""
                    SELECT outcome,retry_ms FROM shared_state.rate_acquire(@environment,@deployment,@policy,@shard,
                        @digest,@limit,@window,@capacity,@recovery,false)
                    """, database);

                command.Parameters.AddWithValue("environment", environment);
                command.Parameters.AddWithValue("deployment", options.EffectiveRateLimitDeployment);
                command.Parameters.AddWithValue("policy", policy.Name);
                command.Parameters.AddWithValue("shard", shard);
                command.Parameters.AddWithValue("digest", digest);
                command.Parameters.AddWithValue("limit", policy.PermitLimit);
                command.Parameters.AddWithValue("window", policy.WindowMilliseconds);
                command.Parameters.AddWithValue("capacity", options.MaximumCallersPerShard);
                command.Parameters.AddWithValue("recovery", recoveryMilliseconds);

                await using var reader = await command.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                {
                    throw new InvalidOperationException("Missing shared counter result.");
                }

                return new SharedRateLimitResult(reader.GetInt32(0), reader.GetInt64(1));
            }
            // Admission SQL uses the independent work token. A caller abort cannot
            // invalidate a direct server rollback; outer disposal still must succeed.
            catch (PostgresException exception) when (IsConfirmedStatementCancellation(
                exception, database.State, CancellationToken.None))
            {
                throw new SharedStateCommandRejectedException(SharedStateCommandRejection.StatementCancellation);
            }
        }, () => database.State, token, callerCancellationToken: cancellationToken), cancellationToken);

    public Task<bool> PrepareAsync(IReadOnlyList<SharedRateLimitPolicy> policies, long recoveryMilliseconds,
        CancellationToken cancellationToken) =>
        connection.ExecuteAsync(async (database, token) =>
        {
            try
            {
                await using var command = PostgresSharedStateConnection.CreateAsyncCommand(PreparationSql, database);

                command.Parameters.AddWithValue("names", policies.Select(policy => policy.Name).ToArray());
                command.Parameters.AddWithValue("limits", policies.Select(policy => policy.PermitLimit).ToArray());
                command.Parameters.AddWithValue("windows", policies.Select(policy => policy.WindowMilliseconds).ToArray());
                command.Parameters.AddWithValue("environment", environment);
                command.Parameters.AddWithValue("deployment", options.EffectiveRateLimitDeployment);
                command.Parameters.AddWithValue("capacity", options.MaximumCallersPerShard);
                command.Parameters.AddWithValue("recovery", recoveryMilliseconds);

                return await command.ExecuteScalarAsync(token) is true;
            }
            catch (PostgresException exception) when (IsConfirmedStatementCancellation(
                exception, database.State, cancellationToken))
            {
                throw new SharedStateCommandRejectedException(SharedStateCommandRejection.StatementCancellation);
            }
        }, cancellationToken);

    // A broken/reset connector or connection-disposal error cannot confirm the rate statement's outcome.
    internal static bool IsConfirmedStatementCancellation(Exception exception, ConnectionState connectionState,
        CancellationToken cancellationToken) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.QueryCanceled }
        && connectionState == ConnectionState.Open
        && !cancellationToken.IsCancellationRequested;
}
