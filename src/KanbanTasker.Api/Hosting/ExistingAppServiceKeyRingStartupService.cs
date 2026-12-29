using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Hosting;

internal sealed class ExistingAppServiceKeyRingStartupService(
    IKeyManager keyManager,
    IOptions<DataProtectionOptions> protectionOptions,
    IOptions<DataProtectionKeyOptions> keyOptions) : IHostedService
{
    internal static void Register(IServiceCollection services)
    {
        // Data Protection has its own hosted warm-up which may generate keys.
        // Run continuity validation before that service and all application workers.
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService, ExistingAppServiceKeyRingStartupService>());
        services.PostConfigure<HostOptions>(options => options.ServicesStartConcurrently = false);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(protectionOptions.Value.ApplicationDiscriminator,
                keyOptions.Value.ApplicationName, StringComparison.Ordinal))
            throw new InvalidOperationException("Existing App Service application identity does not match the expected identity.");

        ValidateExistingKeys(keyManager);
        return Task.CompletedTask;
    }

    internal static void ValidateExistingKeys(IKeyManager keyManager)
    {
        // GetAllKeys and CreateEncryptor read existing material; unlike Protect,
        // neither is permitted to bootstrap an empty repository for this cutover.
        try
        {
            var keys = keyManager.GetAllKeys().Where(key => !key.IsRevoked).ToArray();
            if (keys.Length == 0 || keys.Any(key => key.CreateEncryptor() is null))
                throw new InvalidOperationException();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Do not expose XML key material or storage exception details.
            throw new InvalidOperationException("Existing App Service keys are missing or unreadable; key continuity cannot be verified.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
