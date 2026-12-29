using System.Runtime.InteropServices;
using System.Text.Json;

namespace KanbanTasker.Diagnostics;

/// <summary>A bounded, reviewable local file. No logs, memory, account data, or transmission state.</summary>
public static class LocalDiagnosticsExport
{
    public static string Create(string appVersion, IEnumerable<CrashReport> reports)
    {
        if (!Version.TryParse(appVersion, out _)) throw new ArgumentException("Invalid app version.", nameof(appVersion));
        var faults = reports.Where(r => ReportValidation.IsValid(r) && r.Backend == CaptureBackend.ManagedSdk &&
                IncidentStore.IsRetained(r))
            .DistinctBy(r => r.ReportId).Take(IncidentStore.MaximumReports).ToArray();
        return JsonSerializer.Serialize(new DiagnosticsFile(1, appVersion, Environment.Version.ToString(),
            Environment.OSVersion.Version.ToString(), RuntimeInformation.ProcessArchitecture.ToString(), faults),
            IncidentStore.JsonOptions);
    }

    private sealed record DiagnosticsFile(int SchemaVersion, string AppVersion, string RuntimeVersion,
        string OsVersion, string Architecture, CrashReport[] Faults);
}
