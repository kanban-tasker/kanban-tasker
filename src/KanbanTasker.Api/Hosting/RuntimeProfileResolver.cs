using KanbanTasker.DataAccess.Configuration;

namespace KanbanTasker.Api.Hosting;

public static class RuntimeProfileResolver
{
    public static RuntimeProfile Resolve(IConfiguration configuration)
    {
        var runtime = new RuntimeOptions
        {
            Topology = ReadName(configuration, "Runtime:Topology", RuntimeTopology.Single),
            Role = ReadName(configuration, "Runtime:Role", RuntimeRole.Combined),
            Migrations = ReadName(configuration, "Runtime:Migrations", RuntimeMigrations.Auto)
        };
        var sharedState = new SharedStateOptions
        {
            Provider = ReadName(configuration, "SharedState:Provider", SharedStateProvider.Memory)
        };
        var provider = ResolveDatabaseProvider(configuration["Database:Provider"]);
        var profile = new RuntimeProfile(runtime, sharedState, provider);
        ValidatePostgres(profile, configuration);
        Validate(profile, configuration.GetValue("Database:EnsureCreated", false));
        ValidateSharedCryptography(profile, configuration);
        return profile;
    }

    private static void ValidateSharedCryptography(RuntimeProfile profile, IConfiguration configuration)
    {
        if (profile.Runtime.Topology != RuntimeTopology.Multi) return;

        var keys = configuration.GetSection(DataProtectionKeyOptions.SectionName).Get<DataProtectionKeyOptions>();
        if (keys is null || !keys.IsExplicit)
            throw new InvalidOperationException("Multi topology requires an explicit shared Data Protection repository and application identity.");
        // Host-specific migration verification is additionally enforced by the key-store composition.
        keys.Validate(isAppService: false);
        KanbanTasker.Api.Identity.IdentityTokenCacheRegistration.RequiresDistributedCache(configuration, profile);
    }

    private static void Validate(RuntimeProfile profile, bool ensureCreated)
    {
        if (profile.Runtime.Role != RuntimeRole.Combined && profile.Runtime.Topology != RuntimeTopology.Multi)
        {
            throw new InvalidOperationException("Separate API/Worker roles require Runtime:Topology=Multi.");
        }

        if (profile.Runtime.Migrations == RuntimeMigrations.Explicit && ensureCreated)
        {
            throw new InvalidOperationException("Explicit migrations cannot be combined with Database:EnsureCreated.");
        }

        if (profile.Runtime.Topology != RuntimeTopology.Multi)
        {
            return;
        }

        if (profile.DatabaseProvider == KanbanDatabaseProvider.Sqlite)
        {
            throw new InvalidOperationException("Multi topology requires PostgreSQL or SQL Server; SQLite is single-instance only.");
        }

        if (profile.SharedState.Provider == SharedStateProvider.Memory)
        {
            throw new InvalidOperationException("Multi topology requires Redis or PostgreSQL shared state; memory fallback is forbidden.");
        }

        if (profile.Runtime.Migrations != RuntimeMigrations.Explicit)
        {
            throw new InvalidOperationException("Multi topology requires Runtime:Migrations=Explicit.");
        }
    }

    private static void ValidatePostgres(RuntimeProfile profile, IConfiguration configuration)
    {
        if (profile.SharedState.Provider != SharedStateProvider.Postgres) return;
        if (profile.DatabaseProvider != KanbanDatabaseProvider.Postgres
            || profile.Runtime.Migrations != RuntimeMigrations.Explicit)
            throw new InvalidOperationException("PostgreSQL shared state requires the Kanban PostgreSQL database and explicit migrations.");
        if (!string.Equals(configuration["Authentication:TokenCache:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PostgreSQL shared state requires PostgreSQL identity token caching.");
    }

    private static KanbanDatabaseProvider ResolveDatabaseProvider(string? configured) => configured?.Trim().ToLowerInvariant() switch
    {
        null or "sqlite" => KanbanDatabaseProvider.Sqlite,
        "postgres" or "postgresql" => KanbanDatabaseProvider.Postgres,
        "sqlserver" => KanbanDatabaseProvider.SqlServer,
        _ => throw new InvalidOperationException("Database:Provider must be Sqlite, Postgres, PostgreSQL or SqlServer.")
    };

    private static T ReadName<T>(IConfiguration configuration, string key, T defaultValue) where T : struct, Enum
    {
        var value = configuration[key];
        if (value is null)
        {
            return defaultValue;
        }

        var namedValue = Enum.GetNames<T>().FirstOrDefault(name => name.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase));
        return namedValue is not null
            ? Enum.Parse<T>(namedValue)
            : throw new InvalidOperationException($"{key} must be one of: {string.Join(", ", Enum.GetNames<T>())}.");
    }
}
