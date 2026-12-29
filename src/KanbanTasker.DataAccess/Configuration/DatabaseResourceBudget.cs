using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace KanbanTasker.DataAccess.Configuration;

/// <summary>Explicit per-process bounds. Unset values preserve existing provider configuration.</summary>
public sealed class DatabaseResourceBudget
{
    public int? PostgresMinimumConnections { get; init; }
    public int? MaximumConnections { get; init; }
    public int? ConnectionTimeoutSeconds { get; init; }
    public int? CommandTimeoutSeconds { get; init; }

    public void Validate(KanbanDatabaseProvider provider)
    {
        RequireRange(PostgresMinimumConnections, 0, 1000, nameof(PostgresMinimumConnections));
        if (PostgresMinimumConnections.HasValue && provider != KanbanDatabaseProvider.Postgres)
            throw new InvalidOperationException("PostgresMinimumConnections requires PostgreSQL.");
        RequireRange(MaximumConnections, 1, 1000, nameof(MaximumConnections));
        RequireRange(ConnectionTimeoutSeconds, 1, 60, nameof(ConnectionTimeoutSeconds));
        RequireRange(CommandTimeoutSeconds, 1, 300, nameof(CommandTimeoutSeconds));
        if (provider == KanbanDatabaseProvider.Sqlite && (MaximumConnections.HasValue || ConnectionTimeoutSeconds.HasValue))
            throw new InvalidOperationException("SQLite does not support network connection budgets. Configure only its command timeout.");
    }

    public string Apply(KanbanDatabaseProvider provider, string connectionString)
    {
        Validate(provider);
        if (PostgresMinimumConnections is null && MaximumConnections is null && ConnectionTimeoutSeconds is null && CommandTimeoutSeconds is null)
            return connectionString;

        return provider switch
        {
            KanbanDatabaseProvider.Postgres => ApplyPostgres(connectionString),
            KanbanDatabaseProvider.SqlServer => ApplySqlServer(connectionString),
            KanbanDatabaseProvider.Sqlite => ApplySqlite(connectionString),
            _ => throw new InvalidOperationException("Unsupported database provider.")
        };
    }

    private string ApplyPostgres(string source)
    {
        var builder = new NpgsqlConnectionStringBuilder(source);
        if (PostgresMinimumConnections is { } minimum)
        {
            RequirePooling(builder.Pooling, minimum, MaximumConnections ?? builder.MaxPoolSize);
            builder.MinPoolSize = minimum;
        }
        if (MaximumConnections is { } maximum)
        {
            RequirePooling(builder.Pooling, builder.MinPoolSize, maximum);
            builder.MaxPoolSize = maximum;
        }
        if (ConnectionTimeoutSeconds is { } connectionTimeout) builder.Timeout = connectionTimeout;
        if (CommandTimeoutSeconds is { } commandTimeout) builder.CommandTimeout = commandTimeout;
        return builder.ConnectionString;
    }

    private string ApplySqlServer(string source)
    {
        var builder = new SqlConnectionStringBuilder(source);
        if (MaximumConnections is { } maximum)
        {
            RequirePooling(builder.Pooling, builder.MinPoolSize, maximum);
            builder.MaxPoolSize = maximum;
        }
        if (ConnectionTimeoutSeconds is { } connectionTimeout) builder.ConnectTimeout = connectionTimeout;
        if (CommandTimeoutSeconds is { } commandTimeout) builder.CommandTimeout = commandTimeout;
        return builder.ConnectionString;
    }

    private string ApplySqlite(string source)
    {
        var builder = new SqliteConnectionStringBuilder(source);
        if (CommandTimeoutSeconds is { } timeout) builder.DefaultTimeout = timeout;
        return builder.ConnectionString;
    }

    private static void RequirePooling(bool pooling, int minimum, int maximum)
    {
        if (!pooling || minimum > maximum)
            throw new InvalidOperationException("A connection budget requires pooling and a minimum pool size no larger than its maximum.");
    }

    private static void RequireRange(int? value, int minimum, int maximum, string name)
    {
        if (value.HasValue && (value < minimum || value > maximum))
            throw new InvalidOperationException($"Database:Budget:{name} must be between {minimum} and {maximum}.");
    }
}
