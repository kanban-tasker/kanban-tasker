using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class LocalReportInboxTests
{
    [Fact] public void RetriedAndConflictingPayloadsDoNotCreateExtraReports()
    {
        var root = NewRoot(); var inbox = new LocalReportInbox(root);
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException());
        Assert.Equal(InboxResult.Accepted, inbox.Accept(report, DateTimeOffset.UtcNow));
        Assert.Equal(InboxResult.Duplicate, inbox.Accept(report, DateTimeOffset.UtcNow));
        Assert.Equal(InboxResult.Conflict, inbox.Accept(report with { AppVersion = "2.0.5.0" }, DateTimeOffset.UtcNow));
        Assert.Single(Directory.GetFiles(root));
    }

    [Fact] public void RetentionOnlyRemovesOwnedExpiredReports()
    {
        var root = NewRoot(); var inbox = new LocalReportInbox(root);
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException());
        inbox.Accept(report, DateTimeOffset.UtcNow);
        var path = Path.Combine(root, report.ReportId.ToString("N") + ".json");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-31));
        var unrelated = Path.Combine(root, "retained-evidence.json");
        File.WriteAllText(unrelated, "preserve"); File.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddDays(-31));
        Assert.Equal(InboxResult.Accepted, inbox.Accept(report with { ReportId = Guid.NewGuid() }, DateTimeOffset.UtcNow));
        Assert.False(File.Exists(path)); Assert.True(File.Exists(unrelated));
    }

    [Fact] public void FullInboxRejectsNewReportsButAcknowledgesIdenticalRetry()
    {
        var root = NewRoot(); var inbox = new LocalReportInbox(root);
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException());
        inbox.Accept(report, DateTimeOffset.UtcNow);
        for (var i = 1; i < LocalReportInbox.MaximumReports; i++) File.WriteAllText(Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"), "{}");
        Assert.Equal(InboxResult.Full, inbox.Accept(report with { ReportId = Guid.NewGuid() }, DateTimeOffset.UtcNow));
        Assert.Equal(InboxResult.Duplicate, inbox.Accept(report, DateTimeOffset.UtcNow));
        Assert.Equal(LocalReportInbox.MaximumReports, Directory.GetFiles(root).Length);
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N"));
}
