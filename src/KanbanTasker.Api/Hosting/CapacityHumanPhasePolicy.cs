using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Hosting;

public sealed class CapacityHumanPhaseOptions
{
    public const string SectionName = "CapacityHumanPhase";
    public bool Enabled { get; set; }
    public string CampaignId { get; set; } = "";
    public string CohortId { get; set; } = "";
    public string PhaseId { get; set; } = "";
    public string CampaignCreatedAt { get; set; } = "";
    public string CampaignExpiresAt { get; set; } = "";
    public string NotBefore { get; set; } = "";
    public string ExpiresAt { get; set; } = "";

    internal bool IsValid(string environment) => !Enabled ||
        (environment == "Capacity" && Identifier(CampaignId) && Identifier(CohortId) && Identifier(PhaseId)
            && TryWindow(out _));

    internal bool TryWindow(out CapacityHumanPhaseWindow? window)
    {
        window = null;
        if (!Utc(CampaignCreatedAt, out var created) || !Utc(CampaignExpiresAt, out var campaignEnd)
            || !Utc(NotBefore, out var start) || !Utc(ExpiresAt, out var end)) return false;
        if (campaignEnd <= created || campaignEnd - created > TimeSpan.FromHours(6)
            || start < created || end > campaignEnd || end <= start
            || end - start > TimeSpan.FromHours(2)) return false;
        window = new(start, end);
        return true;
    }

    private static bool Identifier(string value) => value is not null &&
        Regex.IsMatch(value, @"\A[a-f0-9]{32}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static bool Utc(string value, out DateTimeOffset result)
    {
        result = default;
        return value is not null && Regex.IsMatch(value,
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)\z",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out result)
            && result.Offset == TimeSpan.Zero;
    }
}

internal sealed record CapacityHumanPhaseWindow(DateTimeOffset NotBefore, DateTimeOffset ExpiresAt);

/// <summary>Restricts new requests; does not cancel or roll back work admitted before closure.</summary>
public sealed class CapacityHumanPhasePolicy
{
    private readonly TimeProvider clock;
    private readonly CapacityHumanPhaseWindow? window;
    private readonly long started;
    private readonly TimeSpan remainingAtStartup;
    private int expired;

    public CapacityHumanPhasePolicy(IOptions<CapacityHumanPhaseOptions> options, IHostEnvironment environment,
        TimeProvider clock)
    {
        this.clock = clock;
        var value = options.Value;
        if (!value.IsValid(environment.EnvironmentName))
            throw new OptionsValidationException(CapacityHumanPhaseOptions.SectionName,
                typeof(CapacityHumanPhaseOptions), ["Capacity human phase bindings are invalid."]);
        if (!value.Enabled) return;
        value.TryWindow(out window);
        started = clock.GetTimestamp();
        remainingAtStartup = window!.ExpiresAt - clock.GetUtcNow();
    }

    public bool IsOpen
    {
        get
        {
            if (window is null) return true;
            if (Volatile.Read(ref expired) != 0) return false;
            var now = clock.GetUtcNow();
            if (now >= window.ExpiresAt || clock.GetElapsedTime(started) >= remainingAtStartup)
            {
                Interlocked.Exchange(ref expired, 1);
                return false;
            }
            return now >= window.NotBefore;
        }
    }
}

public static class CapacityHumanPhaseRegistration
{
    public static IServiceCollection AddCapacityHumanPhase(this IServiceCollection services,
        IConfiguration configuration, string environment)
    {
        var section = configuration.GetSection(CapacityHumanPhaseOptions.SectionName);
        services.AddOptions<CapacityHumanPhaseOptions>().Bind(section)
            .Validate(options => options.IsValid(environment) && (!options.Enabled || KnownFields(section)),
                "Capacity human phase bindings are invalid.")
            .ValidateOnStart();
        services.AddSingleton<CapacityHumanPhasePolicy>();
        if (section.GetValue<bool>(nameof(CapacityHumanPhaseOptions.Enabled)))
            services.AddHealthChecks().AddCheck<CapacityHumanPhaseHealthCheck>("capacity_human_phase", tags: ["ready"]);
        return services;
    }

    private static bool KnownFields(IConfigurationSection section)
    {
        string[] names = ["Enabled", "CampaignId", "CohortId", "PhaseId", "CampaignCreatedAt",
            "CampaignExpiresAt", "NotBefore", "ExpiresAt"];
        return section.GetChildren().All(child => names.Contains(child.Key, StringComparer.OrdinalIgnoreCase)
            && !child.GetChildren().Any());
    }
}

public sealed class CapacityHumanPhaseHealthCheck(CapacityHumanPhasePolicy policy) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default) => Task.FromResult(policy.IsOpen
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Capacity human phase is closed."));
}
