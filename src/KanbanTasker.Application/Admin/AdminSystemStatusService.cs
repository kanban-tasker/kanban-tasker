using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public sealed class AdminSystemStatusService(
    IEnumerable<IAdminSystemProbe> probes,
    IAdminRuntimeInfo runtime,
    IAdminObservabilityRepository audit,
    TimeProvider clock)
{
    public async Task<AdminSystemStatusDto> GetAsync(CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6), clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        AdminSystemCheckDto[] checks;
        try
        {
            checks = await Task.WhenAll(probes.Select(probe => CheckAsync(probe, budget.Token, ct)));
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            using var auditBudget = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
            await audit.RecordAsync("system.status", null, null, "canceled", auditBudget.Token);
            throw;
        }
        var assessedAt = clock.GetUtcNow();
        var result = new AdminSystemStatusDto(runtime.Environment, runtime.Build, assessedAt,
            [new("api", "instance", "available", null, assessedAt), .. checks]);
        try
        {
            await audit.RecordAsync("system.status", null, null, "succeeded", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { throw new AdminDiagnosticsUnavailableException(); }
        return result;
    }

    private async Task<AdminSystemCheckDto> CheckAsync(IAdminSystemProbe probe, CancellationToken budget, CancellationToken request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget, deadline.Token);
        AdminProbeResult result;
        try
        {
            result = await probe.CheckAsync(timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { result = new("unavailable", "timeout"); }
        catch (Exception) { result = new("unavailable", "dependency_unavailable"); }
        return new(probe.Key, probe.Kind, SafeState(result.State), SafeCode(result.Code), clock.GetUtcNow());
    }

    private static string SafeState(string state) => state is "available" or "disabled" or "misconfigured" ? state : "unavailable";
    private static string? SafeCode(string? code) => code switch
    {
        null => null,
        "not_configured" or "check_not_enabled" or "configuration_invalid" or "service_auth_failed" or "timeout" or "dependency_unavailable" => code,
        _ => "dependency_unavailable"
    };
}
