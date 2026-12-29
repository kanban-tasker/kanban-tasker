using KanbanTasker.DataAccess.Repositories.Contracts;
using Npgsql;

namespace KanbanTasker.DataAccess.SharedState;

/// <summary>Non-mutating, selected-provider capability check under the actual runtime role.</summary>
public sealed class PostgresSharedStateSchemaReadiness : ISharedStateSchemaReadiness
{
    private readonly PostgresSharedStateConnection connection;
    private readonly string[] tables;
    private readonly string[] functions;

    public PostgresSharedStateSchemaReadiness(PostgresSharedStateConnection connection,
        bool billing, bool identity, bool cleanup)
    {
        this.connection = connection;
        var requiredTables = new List<string>
        {
            "shared_state.\"SharedRateLimitPartitions\"", "shared_state.\"SharedRateLimitCounters\""
        };
        var requiredFunctions = new List<string>
        {
            "shared_state.rate_acquire(text,text,text,integer,text,integer,bigint,integer,bigint,boolean)"
        };
        if (billing)
        {
            requiredTables.Add("shared_state.\"BillingReadCacheEntries\"");
            requiredFunctions.AddRange([
                "shared_state.billing_read(text,text,text,uuid,bigint,boolean,integer)",
                "shared_state.billing_publish(text,text,text,uuid,bytea,bigint)",
                "shared_state.billing_abandon(text,text,text,uuid)"
            ]);
        }
        if (identity)
        {
            requiredTables.Add("shared_state.\"IdentityTokenCacheEntries\"");
            requiredFunctions.Add("shared_state.identity_read(text,text,text)");
        }
        if (cleanup) requiredFunctions.Add("shared_state.rate_cleanup(text,text,integer)");
        tables = requiredTables.ToArray();
        functions = requiredFunctions.ToArray();
    }

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken) => connection.ExecuteAsync(async (database, token) =>
    {
        await using var command = PostgresSharedStateConnection.CreateAsyncCommand("""
            SELECT coalesce(has_schema_privilege(current_user,to_regnamespace('shared_state'),'USAGE'),false)
                AND (SELECT bool_and(coalesce(has_table_privilege(current_user,to_regclass(relation),permission),false))
                    FROM unnest(@tables) AS relation CROSS JOIN
                        unnest(ARRAY['SELECT','INSERT','UPDATE','DELETE']) AS permission)
                AND (SELECT bool_and(coalesce(has_function_privilege(current_user,to_regprocedure(signature),'EXECUTE'),false))
                    FROM unnest(@functions) AS signature)
            """, database);
        command.Parameters.AddWithValue("tables", tables);
        command.Parameters.AddWithValue("functions", functions);
        return await command.ExecuteScalarAsync(token) is true;
    }, cancellationToken);
}
