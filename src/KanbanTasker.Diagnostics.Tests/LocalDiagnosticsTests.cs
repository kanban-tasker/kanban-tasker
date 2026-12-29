using System.Text.Json;
using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class LocalDiagnosticsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N"));
    private IncidentStore Create() => new(root);

    [Fact]
    public void PresentedPromptNeverRepeatsButReportRemainsAvailableForManualExport()
    {
        var store = Create();
        var report = Fault(store);
        EndSession(store);
        Assert.Single(store.Pending());
        Assert.True(store.MarkPromptPresented(report.ReportId));
        Assert.False(store.MarkPromptPresented(report.ReportId));
        var reopened = Create();
        Assert.Empty(reopened.Pending());
        Assert.Equal(report.ReportId, Assert.Single(reopened.RecentManagedFaults()).ReportId);
        Assert.Equal(ReportDecision.AwaitingConsent, reopened.Get(report.ReportId)!.Decision);
        Assert.Empty(reopened.Approved());
    }

    [Fact]
    public void LivingSessionCannotPromptExportOrBeMarkedPresented()
    {
        var store = Create(); var report = Fault(store);
        Assert.Empty(store.Pending()); Assert.Empty(store.RecentManagedFaults());
        Assert.False(store.MarkPromptPresented(report.ReportId));
    }

    [Theory]
    [InlineData("clean")][InlineData("recovered")][InlineData("missing")][InlineData("corrupt")]
    [InlineData("mismatched-id")][InlineData("invalid-pid")][InlineData("invalid-start")][InlineData("later-start")]
    public void InvalidOrNonfatalEvidenceCannotPromptOrAppearInExport(string scenario)
    {
        var store = Create(); var report = Fault(store);
        EndSession(store);
        var path = Path.Combine(root, $"session-{store.Session.Id:N}.json");
        switch (scenario)
        {
            case "clean": EndSession(store, clean: true); break;
            case "recovered": store.DiscardRecoveredCandidate(report.ReportId); break;
            case "missing": File.Delete(path); break;
            case "corrupt": File.WriteAllText(path, "{broken"); break;
            case "mismatched-id": WriteSession(store.Session with { Id = Guid.NewGuid(), ProcessId = int.MaxValue }); break;
            case "invalid-pid": WriteSession(store.Session with { ProcessId = -1 }); break;
            case "invalid-start": WriteSession(store.Session with { ProcessId = int.MaxValue, ProcessStartTicks = 0 }); break;
            case "later-start": WriteSession(store.Session with { ProcessId = int.MaxValue, ProcessStartTicks = report.OccurredAt.AddDays(1).UtcTicks }); break;
        }
        Assert.Empty(store.Pending()); Assert.Empty(store.RecentManagedFaults());
        Assert.False(store.MarkPromptPresented(report.ReportId));
    }

    [Fact]
    public void FutureDatedFaultCannotPromptOrExport()
    {
        var store = Create();
        store.Capture(CrashReport.FromException(store.Session.Id, new Exception()) with { OccurredAt = DateTimeOffset.UtcNow.AddDays(1) });
        EndSession(store);
        Assert.Empty(store.Pending()); Assert.Empty(store.RecentManagedFaults());
    }

    [Fact]
    public void LockedPromptRecordDoesNotAuthorizePromptAndCanBeRetriedAfterStorageRecovers()
    {
        var store = Create(); var report = Fault(store); EndSession(store);
        using (File.Open(Path.Combine(root, $"report-{report.ReportId:N}.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(store.MarkPromptPresented(report.ReportId));
        Assert.True(store.MarkPromptPresented(report.ReportId));
    }

    [Fact]
    public void ExportContainsOnlyTechnicalFieldsAndDoesNotChangeReportState()
    {
        var store = Create(); var report = Fault(store); EndSession(store);
        var before = File.ReadAllBytes(Path.Combine(root, $"report-{report.ReportId:N}.json"));
        var json = LocalDiagnosticsExport.Create("2.0.4.14", store.RecentManagedFaults());
        using var document = JsonDocument.Parse(json);
        Assert.Equal("2.0.4.14", document.RootElement.GetProperty("AppVersion").GetString());
        Assert.Single(document.RootElement.GetProperty("Faults").EnumerateArray());
        Assert.DoesNotContain("PRIVATE", json); Assert.DoesNotContain("example.invalid", json);
        Assert.DoesNotContain("Decision", json); Assert.DoesNotContain("ApprovedAt", json);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, $"report-{report.ReportId:N}.json")));
        Assert.Empty(store.Approved());
    }

    [Fact]
    public void ExportIsBoundedDeduplicatedAndRejectsInvalidOrNativeRecords()
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new Exception());
        var reports = Enumerable.Range(0, 30).Select(_ => report with { ReportId = Guid.NewGuid() }).ToArray();
        using var bounded = JsonDocument.Parse(LocalDiagnosticsExport.Create("2.0.4.0", reports));
        Assert.Equal(IncidentStore.MaximumReports, bounded.RootElement.GetProperty("Faults").GetArrayLength());
        using var filtered = JsonDocument.Parse(LocalDiagnosticsExport.Create("2.0.4.0", [report, report,
            report with { Backend = CaptureBackend.Crashpad }, report with { AppVersion = "PRIVATE" }]));
        Assert.Single(filtered.RootElement.GetProperty("Faults").EnumerateArray());
    }

    [Fact]
    public void ManualExportWithNoCrashContainsVersionsAndNoInventedFault()
    {
        using var document = JsonDocument.Parse(LocalDiagnosticsExport.Create("2.0.4.0", Create().RecentManagedFaults()));
        Assert.Empty(document.RootElement.GetProperty("Faults").EnumerateArray());
    }

    private static CrashReport Fault(IncidentStore store)
    {
        var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException("PRIVATE fake@example.invalid"));
        Assert.True(store.Capture(report)); return report;
    }
    private void EndSession(IncidentStore store, bool clean = false) => WriteSession(store.Session with { ProcessId = int.MaxValue, CleanExit = clean });
    private void WriteSession(CrashSession session)
    {
        // Preserve the filename of the actual session when deliberately testing a mismatched record ID.
        var path = Directory.GetFiles(root, "session-*.json").Single();
        File.WriteAllText(path, JsonSerializer.Serialize(session));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
