using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Ai.Region;

internal static class AiRegionRegistration
{
    public static void AddAiRegion(this IServiceCollection services, IConfiguration configuration, CommunityFeatures? community)
    {
        var section = configuration.GetSection(AiRegionOptions.SectionName);
        var options = section.Get<AiRegionOptions>() ?? new();
        services.Configure<AiRegionOptions>(section);
        switch (options.Mode)
        {
            case "GeoIP":
                if (!string.IsNullOrEmpty(options.CountryCode))
                    throw new InvalidOperationException("AiRegion:CountryCode requires AiRegion:Mode=SingleCountry.");

                services.AddSingleton<MaxMindCountryDatabase>();
                if (community is null || community.AiEnabled)
                {
                    services.AddHostedService<CountryDatabaseSyncService>();
                    services.AddHostedService(provider => provider.GetRequiredService<MaxMindCountryDatabase>());
                }
                services.AddScoped<IAiRegionContext, HttpAiRegionContext>();
                break;

            case "SingleCountry":
                if (community is not { AiEnabled: true } || configuration["Installation:Profile"] != "SelfHosted"
                    || configuration.GetValue<bool?>("Billing:Enabled") != false)
                    throw new InvalidOperationException("SingleCountry requires SelfHosted with Billing disabled and AI enabled.");
                if (options.IngressVerified || !string.IsNullOrEmpty(options.DatabasePath)
                    || !string.IsNullOrEmpty(options.StorageBlobUri) || section["MaximumDatabaseAgeDays"] is not null)
                    throw new InvalidOperationException("Remove GeoIP settings before selecting SingleCountry.");

                var context = new SingleCountryContext(options.CountryCode);
                if (!new AiRegionalPolicy(context).GetAvailability().Available)
                    throw new InvalidOperationException("SingleCountry requires a supported uppercase two-letter AiRegion:CountryCode.");
                services.AddSingleton<IAiRegionContext>(context);
                break;

            default:
                throw new InvalidOperationException("AiRegion:Mode must be GeoIP or SingleCountry.");
        }

        services.AddScoped<IAiRegionalPolicy, ObservedAiRegionalPolicy>();
        services.AddExceptionHandler<AiRegionExceptionHandler>();
    }

    // The operator confines the entire installation to this location. Never accept a client override.
    private sealed class SingleCountryContext(string countryCode) : IAiRegionContext
    {
        private readonly AiRegionLocation _location = new(countryCode, true);

        public AiRegionLocation Resolve() => _location;
    }
}
