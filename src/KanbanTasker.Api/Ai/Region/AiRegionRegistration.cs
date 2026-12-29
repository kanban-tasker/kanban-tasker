using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Ai.Region;

internal static class AiRegionRegistration
{
    public static void AddAiRegion(this IServiceCollection services, IConfiguration configuration, CommunityFeatures? community)
    {
        var section = configuration.GetSection(AiRegionOptions.SectionName);
        var options = section.Get<AiRegionOptions>() ?? new();
        services.Configure<AiRegionOptions>(section);
        services.AddExceptionHandler<AiRegionExceptionHandler>();
        if (options.Mode is "SingleCountry" or "Disabled" &&
            (options.IngressVerified || !string.IsNullOrEmpty(options.DatabasePath)
             || !string.IsNullOrEmpty(options.StorageBlobUri) || section["MaximumDatabaseAgeDays"] is not null))
            throw new InvalidOperationException($"Remove GeoIP settings before selecting {options.Mode}.");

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
                var context = new SingleCountryContext(options.CountryCode);
                if (!new AiRegionalPolicy(context).GetAvailability().Available)
                    throw new InvalidOperationException("SingleCountry requires a supported uppercase two-letter AiRegion:CountryCode.");
                services.AddSingleton<IAiRegionContext>(context);
                break;

            case "Disabled":
                // Only a validated independent installation can delegate location enforcement.
                var profile = configuration["Installation:Profile"];
                if (community is not { AiEnabled: true } || profile is not ("SelfHosted" or "SelfHostedWithBilling")
                    || configuration.GetValue<bool?>("Billing:Enabled") != (profile == "SelfHostedWithBilling"))
                    throw new InvalidOperationException("Disabling regional checks requires an AI-enabled self-hosted installation.");
                if (!string.IsNullOrEmpty(options.CountryCode))
                    throw new InvalidOperationException("Remove AiRegion:CountryCode before disabling regional checks.");

                services.AddSingleton<IAiRegionalPolicy>(new OperatorRegionalPolicy());
                return;

            default:
                throw new InvalidOperationException("AiRegion:Mode must be GeoIP, SingleCountry or Disabled.");
        }

        services.AddScoped<IAiRegionalPolicy, ObservedAiRegionalPolicy>();
    }

    // No synthetic location or provider approval. Feature, workspace and Billing checks remain separate.
    private sealed class OperatorRegionalPolicy : IAiRegionalPolicy
    {
        public AiAvailabilityDto GetAvailability() => new(true, null, "operator-managed-v1");

        public void EnsureNewWorkAllowed()
        {
            // The operator enforces geographical restrictions outside Kanban.
        }
    }

    // The operator confines the entire installation to this location. Never accept a client override.
    private sealed class SingleCountryContext(string countryCode) : IAiRegionContext
    {
        private readonly AiRegionLocation _location = new(countryCode, true);

        public AiRegionLocation Resolve() => _location;
    }
}
