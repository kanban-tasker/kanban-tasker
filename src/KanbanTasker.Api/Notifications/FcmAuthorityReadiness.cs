using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class FcmAuthorityReadinessState
{
    private volatile FcmAuthorityReadinessStatus _status = FcmAuthorityReadinessStatus.NotRequested;

    public FcmAuthorityReadinessStatus Status => _status;

    public void MarkPending() => _status = FcmAuthorityReadinessStatus.Pending;
    public void MarkReady() => _status = FcmAuthorityReadinessStatus.Ready;
    public void MarkFailed() => _status = FcmAuthorityReadinessStatus.Failed;
}

public enum FcmAuthorityReadinessStatus
{
    NotRequested,
    Pending,
    Ready,
    Failed
}

public sealed class FcmAuthorityStartupService(
    IOptions<NotificationOptions> options,
    IFcmAccessTokenProvider accessTokenProvider,
    FcmAuthorityReadinessState readiness,
    ILogger<FcmAuthorityStartupService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Push.Fcm.ValidateAuthorityOnStartup)
        {
            return;
        }

        readiness.MarkPending();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var token = await accessTokenProvider.GetAccessTokenAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new InvalidOperationException("FCM authority returned an empty credential.");
            }

            readiness.MarkReady();
            logger.LogInformation("FCM authority startup validation succeeded.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            readiness.MarkFailed();
            logger.LogError("FCM authority startup validation failed.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class FcmAuthorityHealthCheck(FcmAuthorityReadinessState readiness) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(readiness.Status switch
        {
            FcmAuthorityReadinessStatus.NotRequested => HealthCheckResult.Healthy("FCM authority validation was not requested."),
            FcmAuthorityReadinessStatus.Ready => HealthCheckResult.Healthy("FCM authority is ready."),
            FcmAuthorityReadinessStatus.Pending => HealthCheckResult.Degraded("FCM authority validation is pending."),
            _ => HealthCheckResult.Unhealthy("FCM authority validation failed.")
        });
}
