using System.Text.Json;
using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class ApprovedReportRetryTests
{
    [Fact] public async Task OnlyApprovedUnexpiredReportsAreEligibleAndPassIsBounded()
    {
        var store = Create(); var expected = new HashSet<Guid>();
        for (var i = 0; i < 5; i++) expected.Add(Write(store, ReportDecision.Approved).ReportId);
        Write(store, ReportDecision.AwaitingConsent); Write(store, ReportDecision.Declined); Write(store, ReportDecision.Sent);
        Write(store, ReportDecision.Approved, DateTimeOffset.UtcNow.AddDays(-8));
        var attempted = new List<Guid>();
        await new ApprovedReportRetry(store, (id, _) => { attempted.Add(id); return Task.FromResult(false); }).RunAsync();
        Assert.Equal(ApprovedReportRetry.MaximumPerPass, attempted.Count);
        Assert.All(attempted, id => Assert.Contains(id, expected)); Assert.Equal(5, store.Approved().Length);
    }

    [Fact] public async Task ConcurrentPassIsIgnoredAndCancellationStopsFurtherRequests()
    {
        var store = Create(); Write(store, ReportDecision.Approved); Write(store, ReportDecision.Approved);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted = 0; using var cancellation = new CancellationTokenSource();
        var retry = new ApprovedReportRetry(store, async (_, token) => { attempted++; entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return false; });
        var first = retry.RunAsync(cancellation.Token); await entered.Task;
        await retry.RunAsync(); Assert.Equal(1, attempted);
        cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(1, attempted);
    }

    [Fact] public async Task LongRunningSessionCannotSendAnExpiredApprovedRecord()
    {
        var store = Create(); var record = Write(store, ReportDecision.Approved, DateTimeOffset.UtcNow.AddDays(-8));
        Assert.False(await new LocalConsentUploader(store).SendAsync(record.ReportId, new Uri("http://127.0.0.1:1/reports")));
        Assert.Equal(ReportDecision.Approved, store.Get(record.ReportId)!.Decision);
    }

    [Fact] public void ActualBuildVersionIsCapturedInsteadOfAssumingBaseVersion()
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException(), "2.0.4.99");
        Assert.Equal("2.0.4.99", report.AppVersion);
    }

    private static IncidentStore Create() => new(Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N")));
    private static CrashReport Write(IncidentStore store, ReportDecision decision, DateTimeOffset? time = null)
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException()) with { OccurredAt = time ?? DateTimeOffset.UtcNow };
        File.WriteAllText(Path.Combine(store.Root, $"report-{report.ReportId:N}.json"), JsonSerializer.Serialize(new ReportRecord(report, decision)));
        return report;
    }
}
