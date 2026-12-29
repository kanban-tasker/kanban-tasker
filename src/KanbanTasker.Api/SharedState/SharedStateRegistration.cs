using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Api.RateLimiting;

namespace KanbanTasker.Api.SharedState;

internal static class SharedStateRegistration
{
    public static IServiceCollection AddSharedInfrastructure(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment, RuntimeProfile profile)
    {
        services.AddSingleton<RequestRateLimitPolicies>();
        if (profile.SharedState.Provider == SharedStateProvider.Memory)
        {
            services.AddSingleton<IRequestRateLimiter, MemoryRequestRateLimiter>();
            return services;
        }

        if (profile.SharedState.Provider == SharedStateProvider.Postgres)
        {
            PostgresSharedStateRegistration.AddStores(services, configuration, environment.EnvironmentName);
            services.AddSingleton<PostgresRateLimitService>();
            services.AddSingleton<IRequestRateLimiter>(provider => provider.GetRequiredService<PostgresRateLimitService>());
            services.AddHostedService(provider => provider.GetRequiredService<PostgresRateLimitService>());
            if (configuration.GetValue<bool>("Billing:Enabled"))
                services.AddSingleton<IBillingReadCache, PostgresBillingReadCache>();
            return services;
        }

        var limits = configuration.GetSection(RedisRateLimitOptions.SectionName).Get<RedisRateLimitOptions>()
            ?? throw new InvalidOperationException("Shared Redis rate-limit configuration is required.");
        limits.Validate(environment.EnvironmentName);
        services.AddSingleton(limits);
        services.AddSingleton<RedisRateLimitService>();
        services.AddSingleton<IRequestRateLimiter>(provider => provider.GetRequiredService<RedisRateLimitService>());
        services.AddHostedService(provider => provider.GetRequiredService<RedisRateLimitService>());

        if (configuration.GetValue<bool>("Billing:Enabled"))
            AddBillingCache(services, configuration, environment, limits);

        return services;
    }

    private static void AddBillingCache(IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment, RedisRateLimitOptions limits)
    {
        var cache = configuration.GetSection(RedisBillingCacheOptions.SectionName).Get<RedisBillingCacheOptions>()
            ?? throw new InvalidOperationException("A dedicated shared Billing cache configuration is required.");
        cache.Validate(environment.EnvironmentName);
        if (cache.Host.TrimEnd('.').Equals(limits.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)
            && cache.Port == limits.Port)
            throw new InvalidOperationException("Billing caches and security counters require separate Redis stores.");

        services.AddSingleton(cache);
        services.AddSingleton<RedisBillingCacheService>();
        services.AddSingleton<IBillingReadCache>(provider => provider.GetRequiredService<RedisBillingCacheService>());
        services.AddHostedService(provider => provider.GetRequiredService<RedisBillingCacheService>());
    }
}
