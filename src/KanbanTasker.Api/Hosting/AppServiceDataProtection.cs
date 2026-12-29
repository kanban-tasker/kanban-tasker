using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Hosting;

public static class AppServiceDataProtection
{
    public const string KeyDirectory = DataProtectionKeyOptions.ExistingAppServiceKeyDirectory;

    public static IServiceCollection AddKanbanDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var keys = configuration.GetSection(DataProtectionKeyOptions.SectionName).Get<DataProtectionKeyOptions>() ?? new();
        var isAppService = IsLinuxAppService(configuration, OperatingSystem.IsLinux());
        keys.Validate(isAppService);
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(keys));
        var protection = services.AddDataProtection();
        if (keys.UseExistingAppServiceKeyRing)
        {
            if (!isAppService)
                throw new InvalidOperationException("Existing App Service keys require Linux App Service hosting.");
            ValidatePersistentHome(configuration, File.ReadLines("/proc/self/mountinfo"));
            // The configured application name is an assertion, never an override of
            // the legacy host discriminator. Validate before Protect can create keys.
            protection.PersistKeysToFileSystem(new DirectoryInfo(KeyDirectory));
            ExistingAppServiceKeyRingStartupService.Register(services);
            services.AddHostedService<DataProtectionStartupService>();
            return services;
        }
        if (keys.UsesAzure)
        {
            AzureSharedDataProtection.Configure(protection, keys);
            services.AddHostedService<DataProtectionStartupService>();
            return services;
        }
        if (keys.IsExplicit)
        {
            protection.PersistKeysToFileSystem(new DirectoryInfo(keys.KeyDirectory!)).SetApplicationName(keys.ApplicationName!);
            services.AddHostedService<DataProtectionStartupService>();
            return services;
        }
        if (!isAppService)
        {
            return services;
        }

        ValidatePersistentHome(configuration, File.ReadLines("/proc/self/mountinfo"));

        // HOME can be /root in a custom container. Use the actual shared App Service
        // volume, keeping the legacy folder, application discriminator and purposes.
        protection.PersistKeysToFileSystem(new DirectoryInfo(KeyDirectory));
        services.AddHostedService<DataProtectionStartupService>();
        return services;
    }

    public static bool IsLinuxAppService(IConfiguration configuration, bool isLinux) =>
        isLinux && HasAppServiceMarker(configuration);

    public static bool HasAppServiceMarker(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["WEBSITE_INSTANCE_ID"]) ||
        !string.IsNullOrWhiteSpace(configuration["WEBSITE_SITE_NAME"]);

    public static void ValidatePersistentHome(IConfiguration configuration, IEnumerable<string> mountInfo)
    {
        if (!bool.TryParse(configuration["WEBSITES_ENABLE_APP_SERVICE_STORAGE"], out var enabled) || !enabled)
        {
            throw new InvalidOperationException("Data protection requires persistent App Service storage to be enabled.");
        }

        if (!mountInfo.Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 6 } fields && fields[4] == "/home"))
        {
            throw new InvalidOperationException("Data protection requires the shared App Service /home mount.");
        }
    }
}

internal sealed class DataProtectionStartupService(
    IDataProtectionProvider provider,
    ILogger<DataProtectionStartupService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var protector = provider.CreateProtector("KanbanTasker.DataProtection.Startup.v1");
        const string sample = "non-secret readiness check";
        if (protector.Unprotect(protector.Protect(sample)) != sample)
        {
            throw new InvalidOperationException("Data protection readiness failed.");
        }

        logger.LogInformation("Data protection is ready on the configured persistent key store.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
