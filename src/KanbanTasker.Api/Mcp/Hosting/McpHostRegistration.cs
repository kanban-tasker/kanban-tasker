using KanbanTasker.Api.Hosting;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Api.Mcp.Consent;
using KanbanTasker.Api.Mcp.Transport;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Configuration;
using KanbanTasker.DataAccess.Mcp;
using KanbanTasker.Api.Mcp.Admission;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Hosting;

public sealed class McpHostModule : IDisposable
{
    private readonly McpCertificates? certificates;

    internal McpHostModule(string reason, McpCertificates? certificates = null)
    {
        Reason = reason;
        this.certificates = certificates;
    }

    public bool IsRegistered => certificates is not null;
    internal Uri? Resource { get; init; }
    public string Reason { get; }
    public void Dispose() => certificates?.Dispose();
}

public static class McpHostRegistration
{
    public static McpHostModule AddConfiguredMcp(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment, RuntimeProfile runtime, HostingModeState hosting)
    {
        RegisterOptionalSettings(services, configuration.GetSection(McpOptions.SectionName));
        var settings = ReadOptionalSettings(configuration, out var bindingReason);
        if (settings is null)
        {
            return new McpHostModule(bindingReason);
        }

        var rejected = Rejection(settings, runtime, hosting, environment.IsDevelopment());
        if (rejected is not null)
        {
            return new McpHostModule(rejected);
        }

        return RegisterModule(services, configuration, environment, settings, runtime.SharedState.Provider);
    }

    private static void RegisterOptionalSettings(IServiceCollection services, IConfigurationSection section)
    {
        services.AddSingleton<IOptionsChangeTokenSource<McpOptions>>(
            new ConfigurationChangeTokenSource<McpOptions>(section));
        services.Configure<McpOptions>(settings =>
        {
            try
            {
                BindEnabledSettings(section, settings);
                if (!settings.HasValidAccessTokenLifetime())
                {
                    settings.Enabled = false;
                    settings.OAuthEnabled = false;
                }
            }
            catch (InvalidOperationException)
            {
                // A change-token callback must not throw into the running API when
                // optional configuration is malformed. Every module surface checks
                // these gates before using any partially bound authority values.
                settings.Enabled = false;
                settings.OAuthEnabled = false;
            }
        });
    }

    private static void BindEnabledSettings(IConfigurationSection section, McpOptions settings)
    {
        if (!section.GetValue<bool>(nameof(McpOptions.Enabled)) ||
            !section.GetValue<bool>(nameof(McpOptions.OAuthEnabled)))
        {
            return;
        }

        section.Bind(settings);
    }

    private static McpOptions? ReadOptionalSettings(IConfiguration configuration, out string reason)
    {
        reason = "disabled";
        McpOptions settings;
        try
        {
            settings = new McpOptions();
            BindEnabledSettings(configuration.GetSection(McpOptions.SectionName), settings);
        }
        catch (InvalidOperationException)
        {
            // Optional-module binding must not prevent ordinary API startup. Do not
            // log configuration values or resolve these invalid options when mapping.
            reason = "configuration_invalid";
            return null;
        }

        return settings.Enabled && settings.OAuthEnabled ? settings : null;
    }

    private static McpHostModule RegisterModule(IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment, McpOptions settings, SharedStateProvider sharedState)
    {
        if (settings.Concurrency is not { IsValid: true }) return new McpHostModule("concurrency_configuration_invalid");
        int databasePermits;
        try
        {
            var budget = configuration.GetSection("Database:Budget").Get<DatabaseResourceBudget>() ?? new();
            var database = new Npgsql.NpgsqlConnectionStringBuilder(budget.Apply(KanbanDatabaseProvider.Postgres,
                configuration.GetConnectionString("Postgres") ?? string.Empty));
            databasePermits = McpDatabaseAdmission.CheckoutLimit(database.MaxPoolSize);
            if (database.NoResetOnClose || database.Multiplexing || !database.Pooling || database.MaxPoolSize < 4 ||
                database.LoadBalanceHosts || database.Host?.Contains(',') == true)
            {
                return new McpHostModule("pool_configuration_unsupported");
            }
        }
        catch (ArgumentException)
        {
            return new McpHostModule("pool_configuration_unsupported");
        }

        McpCertificates certificates;
        try
        {
            certificates = McpCertificates.Load(settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or InvalidOperationException or ArgumentException)
        {
            // Paths, passwords and provider exception messages never enter diagnostics.
            return new McpHostModule("keys_unavailable");
        }

        services.AddSingleton(settings.Concurrency);
        if (sharedState == SharedStateProvider.Postgres) services.AddSingleton<McpSharedRateBudget>();
        services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor>(provider =>
            new McpDatabaseAdmission(provider.GetRequiredService<IHttpContextAccessor>(), databasePermits, settings.Concurrency.QueueMilliseconds));
        services.AddMcpDataAccess();
        services.AddMcpOAuthKeyRing(settings, certificates.Signing, certificates.Encryption, environment.IsDevelopment());
        services.AddMcpRequestExecution(settings.EnableInitializeCompatibility);
        services.AddSingleton<McpSchemaAvailability>();
        services.AddSingleton<McpIngressSlots>();
        services.AddLogging(logging =>
        {
            logging.AddFilter("OpenIddict", LogLevel.None);
            logging.AddFilter("ModelContextProtocol", LogLevel.None);
        });

        return new McpHostModule("configured", certificates) { Resource = new Uri(settings.Resource) };
    }

    private static string? Rejection(McpOptions settings, RuntimeProfile runtime, HostingModeState hosting, bool development)
    {
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            return "disabled";
        }

        if (!runtime.ServesProductApi || !hosting.IsActive)
        {
            return "runtime_not_serving";
        }

        if (runtime.DatabaseProvider != KanbanDatabaseProvider.Postgres)
        {
            return "postgres_required";
        }

        if (!settings.HasValidAuthority(development) || !settings.HasValidAccessTokenLifetime() ||
            settings.EnabledWriteScopes.Any(scope => scope == DelegatedScopes.Read || !DelegatedScopes.All.Contains(scope)))
        {
            return "configuration_invalid";
        }

        return null;
    }

    public static void UseMcpAdmission(this WebApplication app, McpHostModule module)
    {
        if (!module.IsRegistered)
        {
            return;
        }

        app.UseMiddleware<McpIngressConcurrencyMiddleware>();
        app.UseMiddleware<McpProtocolAdmissionMiddleware>();
        app.UseMiddleware<McpTransportRequestMiddleware>();
        app.UseMiddleware<McpAvailabilityMiddleware>();
    }

    public static void UseMcpIdentity(this WebApplication app, McpHostModule module)
    {
        if (module.IsRegistered)
        {
            app.UseMiddleware<McpAuthenticationMiddleware>();
        }
    }

    public static void MapConfiguredMcp(this WebApplication app, McpHostModule module)
    {
        if (!module.IsRegistered)
        {
            return;
        }

        var settings = app.Services.GetRequiredService<IOptionsMonitor<McpOptions>>().CurrentValue;
        app.MapMcp("/mcp")
            .WithMetadata(new McpEndpointMetadata())
            .RequireAuthorization(McpAuthentication.Policy);
        app.MapMcpResourceDiscovery();
        app.MapMcpConsent(settings);
    }

    public static void UseMcpScopeChallenges(this WebApplication app, McpHostModule module)
    {
        if (module.IsRegistered) app.UseMiddleware<McpScopeChallengeMiddleware>();
    }
}
