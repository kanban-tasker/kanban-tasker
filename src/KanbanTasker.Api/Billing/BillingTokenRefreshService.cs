using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

internal sealed class BillingTokenRefreshService(IBillingGateway gateway, TimeProvider clock,
    ILogger<BillingTokenRefreshService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gateway is not RemoteBillingGateway remote || !remote.IsEnabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await remote.RefreshActiveTokenAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                logger.LogWarning("Billing service token refresh did not complete. Existing expiry remains in force.");
            }
        }
    }
}
