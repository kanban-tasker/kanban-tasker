using System.Net;
using Azure;
using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Notifications;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Diagnostics;

public sealed class AdminBillingProbe(RemoteBillingGateway billing, IOptions<BillingOptions> options) : IAdminSystemProbe
{
    public string Key => "billing";
    public string Kind => "connectivity";

    public async Task<AdminProbeResult> CheckAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var localAuth = string.Equals(settings.AuthProvider, "local", StringComparison.OrdinalIgnoreCase);
        var entraAuth = string.Equals(settings.AuthProvider, "entra", StringComparison.OrdinalIgnoreCase);
        if (!settings.Enabled)
            return new("disabled");
        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(settings.ClientId) ||
            string.IsNullOrWhiteSpace(settings.ClientSecret) ||
            !(localAuth || entraAuth) ||
            entraAuth && string.IsNullOrWhiteSpace(settings.EntraTenantId))
            return new("misconfigured", "configuration_invalid");
        try
        {
            await billing.CheckAvailabilityAsync(ct);
            return new("available");
        }
        catch (BillingGatewayException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new("unavailable", "service_auth_failed");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new("unavailable", "service_auth_failed");
        }
    }
}

public sealed class AdminAttachmentStorageProbe(AzureBlobAttachmentStorage storage, IOptions<AttachmentStorageOptions> options) : IAdminSystemProbe
{
    public string Key => "attachment_storage";
    public string Kind => "connectivity";

    public async Task<AdminProbeResult> CheckAsync(CancellationToken ct)
    {
        var provider = options.Value.Provider;
        if (string.Equals(provider, "Disabled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(provider, "None", StringComparison.OrdinalIgnoreCase))
            return new("disabled");
        if (!storage.IsConfigured || !string.Equals(provider, "AzureBlob", StringComparison.OrdinalIgnoreCase))
            return new("misconfigured", "not_configured");
        try
        {
            await storage.CheckContainerAsync(ct);
            return new("available");
        }
        catch (RequestFailedException ex) when (ex.Status is 401 or 403)
        {
            return new("unavailable", "service_auth_failed");
        }
        catch (FormatException) { return new("misconfigured", "configuration_invalid"); }
        catch (ArgumentException) { return new("misconfigured", "configuration_invalid"); }
    }
}

public sealed class AdminConfigurationProbe(string key, HealthCheckService health, FcmAuthorityReadinessState? fcm = null) : IAdminSystemProbe
{
    public string Key => key;
    public string Kind => "configuration";

    public async Task<AdminProbeResult> CheckAsync(CancellationToken ct)
    {
        if (key == "fcm_authority" && fcm?.Status == FcmAuthorityReadinessStatus.NotRequested)
            return new("disabled", "check_not_enabled");
        var report = await health.CheckHealthAsync(registration => registration.Name == key, ct);
        return report.Entries.TryGetValue(key, out var check) && check.Status == HealthStatus.Healthy
            ? new("available") : new("misconfigured", "configuration_invalid");
    }
}
