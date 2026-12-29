using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record AdminProbeResult(string State, string? Code = null);

public interface IAdminSystemProbe
{
    string Key { get; }
    string Kind { get; }
    Task<AdminProbeResult> CheckAsync(CancellationToken ct);
}

public interface IAdminRuntimeInfo
{
    string Environment { get; }
    AdminBuildDto Build { get; }
}

public sealed class AdminDiagnosticsUnavailableException() : Exception("Diagnostics are unavailable.");
