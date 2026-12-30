using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Api.SharedState;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Web.TokenCacheProviders.Distributed;
using KanbanTasker.DataAccess.Configuration;
using KanbanTasker.DataAccess.SharedState;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Identity;

internal static class IdentityTokenCacheRegistration
{
    public static bool RequiresDistributedCache(IConfiguration configuration, RuntimeProfile profile)
    {
        var name = configuration["Authentication:TokenCache:Provider"] ?? "Memory";
        if (!name.Equals("Memory", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Redis", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Authentication:TokenCache:Provider must be Memory, Redis or Postgres.");
        var postgres = name.Equals("Postgres", StringComparison.OrdinalIgnoreCase);
        if (postgres && (profile.DatabaseProvider != KanbanDatabaseProvider.Postgres
            || profile.SharedState.Provider != SharedStateProvider.Postgres))
            throw new InvalidOperationException("PostgreSQL identity storage requires the PostgreSQL shared-state profile.");
        var distributed = !name.Equals("Memory", StringComparison.OrdinalIgnoreCase);
        if (profile.Runtime.Topology == RuntimeTopology.Multi && !distributed)
            throw new InvalidOperationException("Multi topology requires shared Microsoft identity token caching.");
        return distributed;
    }

    public static void AddSharedIdentityTokenCache(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment, RuntimeProfile profile)
    {
        if (profile.SharedState.Provider == SharedStateProvider.Postgres)
        {
            AddPostgresIdentityCache(services, configuration, environment);
            return;
        }
        if (PreserveSingleInstanceLegacyCache(services, configuration, profile)) return;

        var settings = configuration.GetSection(IdentityTokenCacheOptions.SectionName).Get<IdentityTokenCacheOptions>()
            ?? throw new InvalidOperationException("Shared identity token cache settings are required.");
        settings.Validate(environment.EnvironmentName);
        if (!string.IsNullOrWhiteSpace(configuration["Authentication:TokenCache:RedisConnectionString"]))
            throw new InvalidOperationException("Use typed managed-identity shared token settings, not a Redis connection string.");
        RequireSeparateStore(settings, configuration.GetSection(RedisRateLimitOptions.SectionName).Get<RedisRateLimitOptions>());
        RequireSeparateStore(settings, configuration.GetSection(RedisBillingCacheOptions.SectionName).Get<RedisBillingCacheOptions>());

        services.AddSingleton(settings);
        services.AddSingleton<IdentityTokenCacheConnection>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentityTokenCacheConnection>());
        services.Replace(ServiceDescriptor.Singleton<IDistributedCache>(provider =>
        {
            // Identity.Web otherwise permits Encrypt=true without a registered protector.
            _ = provider.GetRequiredService<IDataProtectionProvider>();
            var connection = provider.GetRequiredService<IdentityTokenCacheConnection>();
            var options = new RedisCacheOptions
            {
                InstanceName = $"kanban:{environment.EnvironmentName}:{settings.Deployment}:identity:v1:",
                ConnectionMultiplexerFactory = connection.GetReadyAsync
            };
            // Redis diagnostics can contain transport details. The adapter surfaces only our sanitized error.
            var redis = new RedisCache(Options.Create(options));
            return new BoundedIdentityTokenCache(redis, settings.MaximumPendingCommands, settings.MaximumPayloadBytes,
                () => connection.IsReady);
        }));
        services.Configure<MsalDistributedTokenCacheAdapterOptions>(ConfigureAdapter);
        // The upstream adapter logs its unnormalized account cache key in verbose diagnostics.
        services.AddSingleton<ILogger<MsalDistributedTokenCacheAdapter>>(NullLogger<MsalDistributedTokenCacheAdapter>.Instance);
    }

    private static void AddPostgresIdentityCache(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        PostgresSharedStateRegistration.AddStores(services, configuration, environment.EnvironmentName);
        services.Replace(ServiceDescriptor.Singleton<IDistributedCache>(provider =>
        {
            _ = provider.GetRequiredService<IDataProtectionProvider>();
            var options = provider.GetRequiredService<PostgresSharedStateOptions>();
            return new BoundedIdentityTokenCache(new PostgresIdentityTokenCache(provider.GetRequiredService<IIdentityTokenRepository>()),
                options.MaximumPendingCommands, options.MaximumIdentityPayloadBytes,
                () => provider.GetRequiredService<IRequestRateLimiter>() is ISharedRateLimitReadiness { IsReady: true });
        }));
        services.Configure<MsalDistributedTokenCacheAdapterOptions>(ConfigureAdapter);
        services.AddSingleton<ILogger<MsalDistributedTokenCacheAdapter>>(NullLogger<MsalDistributedTokenCacheAdapter>.Instance);
    }

    private static bool PreserveSingleInstanceLegacyCache(IServiceCollection services,
        IConfiguration configuration, RuntimeProfile profile)
    {
        var connection = configuration["Authentication:TokenCache:RedisConnectionString"];
        if (string.IsNullOrWhiteSpace(connection)) return false;
        if (profile.Runtime.Topology != RuntimeTopology.Single
            || configuration.GetSection(IdentityTokenCacheOptions.SectionName).Exists())
            throw new InvalidOperationException("Legacy token-cache connection strings are single-instance only and cannot be mixed with shared settings.");

        // Preserve existing keys and serialization for installed single-instance deployments.
        // Migration to the new encrypted namespace is an explicit deployment step.
        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = connection;
            options.InstanceName = configuration["Authentication:TokenCache:RedisInstanceName"] ?? PackageDefaults.DataFolder + ":";
        });
        return true;
    }

    internal static void ConfigureAdapter(MsalDistributedTokenCacheAdapterOptions options)
    {
        options.Encrypt = true;
        options.DisableL1Cache = true;
        options.EnableAsyncL2Write = false;
        // Returning false silently loses writes in Identity.Web. Throw instead; never treat an outage as a miss.
        options.OnL2CacheFailure = _ => throw new IdentityTokenCacheUnavailableException();
    }

    private static void RequireSeparateStore(IdentityTokenCacheOptions tokens, RedisConnectionOptions? other)
    {
        if (other is not null && tokens.Port == other.Port
            && tokens.Host.TrimEnd('.').Equals(other.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Identity tokens require a separate Redis store from security counters and Billing caches.");
    }
}
