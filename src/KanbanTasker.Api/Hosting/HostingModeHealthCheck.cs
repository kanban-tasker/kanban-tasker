using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KanbanTasker.Api.Hosting;

public sealed class HostingModeHealthCheck(HostingModeState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy($"Hosting mode is {state.Name}."));
}
