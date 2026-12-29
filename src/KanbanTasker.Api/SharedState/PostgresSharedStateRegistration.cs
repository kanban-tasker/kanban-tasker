using KanbanTasker.DataAccess.Configuration;
using KanbanTasker.DataAccess.SharedState;
using Microsoft.Extensions.DependencyInjection.Extensions;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Api.Hosting;

namespace KanbanTasker.Api.SharedState;

internal static class PostgresSharedStateRegistration
{
    public static async Task RequireSchemaAsync(IServiceProvider services, RuntimeProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (profile.SharedState.Provider != SharedStateProvider.Postgres)
        {
            return;
        }

        const string unavailable = "Shared PostgreSQL schema or runtime permissions are unavailable. Apply the explicit migration and runtime grants before starting.";
        bool ready;
        try
        {
            ready = await services.GetRequiredService<ISharedStateSchemaReadiness>().IsReadyAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new InvalidOperationException(unavailable);
        }

        if (!ready)
        {
            throw new InvalidOperationException(unavailable);
        }
    }

    public static void AddStores(IServiceCollection services, IConfiguration configuration, string environment)
    {
        var options = configuration.GetSection(PostgresSharedStateOptions.SectionName).Get<PostgresSharedStateOptions>()
            ?? throw new InvalidOperationException("Explicit PostgreSQL shared-state settings are required.");
        options.Validate(environment);

        if (!string.IsNullOrWhiteSpace(configuration["Authentication:TokenCache:RedisConnectionString"]))
        {
            throw new InvalidOperationException("PostgreSQL identity storage cannot use a legacy Redis connection.");
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton(provider => new PostgresSharedStateConnection(
            provider.GetRequiredService<KanbanDataAccessOptions>().ConnectionString, options));

        services.TryAddSingleton<ISharedStateSchemaReadiness>(provider =>
        {
            var profile = provider.GetRequiredService<RuntimeProfile>();
            return new PostgresSharedStateSchemaReadiness(provider.GetRequiredService<PostgresSharedStateConnection>(),
                configuration.GetValue<bool>("Billing:Enabled") || profile.StartsWorkers, true, profile.StartsWorkers);
        });

        services.TryAddSingleton<ISharedRateLimitRepository>(provider => new PostgresRateLimitStore(
            provider.GetRequiredService<PostgresSharedStateConnection>(), options, environment));
        services.TryAddSingleton<ISharedBillingReadRepository>(provider => new PostgresBillingReadStore(
            provider.GetRequiredService<PostgresSharedStateConnection>(), options, environment));
        services.TryAddSingleton<IIdentityTokenRepository>(provider => new PostgresIdentityTokenStore(
            provider.GetRequiredService<PostgresSharedStateConnection>(), options, environment));
    }
}
