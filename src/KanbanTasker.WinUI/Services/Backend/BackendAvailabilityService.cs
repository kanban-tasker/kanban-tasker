using KanbanTasker.Shared.Services;
using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Services.Backend;

public sealed class BackendAvailabilityService(
    HttpClient httpClient,
    IConfiguration configuration,
    IWorkspaceDataModeService dataModeService,
    ILoggerService logger) : IBackendAvailabilityService
{
    public bool IsCloudMode => dataModeService.IsCloudMode;

    public async Task<BackendAvailabilitySnapshot> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (dataModeService.IsLocalOnly)
            return new BackendAvailabilitySnapshot(BackendAvailabilityState.Unavailable, string.Empty, "Local-only installation.");
        var backendUrl = BackendAddressResolver.Resolve(
            configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false));
        if (!Uri.TryCreate(backendUrl, UriKind.Absolute, out var baseUri))
        {
            LogProbeOutcome("outcome=misconfigured elapsedMs=0");
            return new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Misconfigured,
                backendUrl,
                "Backend:BaseUrl is not a valid URL.");
        }

        var healthPath = configuration["Backend:HealthPath"];
        if (string.IsNullOrWhiteSpace(healthPath))
        {
            healthPath = "/health";
        }

        var healthUri = new Uri(baseUri, healthPath);
        var timeoutSeconds = Math.Clamp(configuration.GetValue("Backend:HealthTimeoutSeconds", 3), 1, 30);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var elapsed = Stopwatch.StartNew();

        try
        {
            using var response = await httpClient.GetAsync(healthUri, timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                return new BackendAvailabilitySnapshot(
                    BackendAvailabilityState.Available,
                    backendUrl,
                    "Kanban backend is reachable.");
            }

            LogProbeOutcome($"outcome=http-status status={(int)response.StatusCode} elapsedMs={elapsed.ElapsedMilliseconds}");
            return new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Unavailable,
                backendUrl,
                $"Kanban backend returned {(int)response.StatusCode} {response.ReasonPhrase} from {healthPath}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogProbeOutcome($"outcome=caller-canceled elapsedMs={elapsed.ElapsedMilliseconds}", callerCanceled: true);
            throw;
        }
        catch (OperationCanceledException)
        {
            LogProbeOutcome($"outcome=timeout elapsedMs={elapsed.ElapsedMilliseconds}");
            return new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Unavailable,
                backendUrl,
                $"Kanban backend did not respond within {timeoutSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            LogProbeOutcome($"outcome=transport error={ex.HttpRequestError} hResult={ex.HResult} elapsedMs={elapsed.ElapsedMilliseconds}");
            return new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Unavailable,
                backendUrl,
                $"Kanban backend is not reachable at {backendUrl}. {ex.Message}");
        }
        catch (Exception ex)
        {
            LogProbeOutcome($"outcome=unexpected hResult={ex.HResult} elapsedMs={elapsed.ElapsedMilliseconds}");
            return new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Unavailable,
                backendUrl,
                $"Kanban backend health check failed: {ex.Message}");
        }
    }

    private void LogProbeOutcome(string diagnostic, bool callerCanceled = false)
    {
        try
        {
            if (callerCanceled)
            {
                logger.Debug($"Backend health probe: {diagnostic}");
            }
            else
            {
                logger.Warn($"Backend health probe: {diagnostic}");
            }
        }
        catch (Exception)
        {
            // Diagnostic sink failures must not change availability or cancellation.
        }
    }
}
