using System.Text.Json;
using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class ManagedFaultRecorderTests : IDisposable
{
    private readonly IncidentStore store = new(Path.Combine(Path.GetTempPath(), "KanbanFaultIdentityTests", Guid.NewGuid().ToString("N")));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EvictedUndeletableCandidateCannotSuppressALaterFatalOccurrence(bool recaptureRecoverable)
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new ArgumentException();
        var evicted = recorder.Capture(exception, recoverable: true);
        var path = Path.Combine(store.Root, $"report-{evicted:N}.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (var i = 0; i < IncidentStore.MaximumReports; i++) recorder.Capture(new InvalidOperationException(), recoverable: true);
            Assert.NotNull(store.Get(evicted)); // Eviction could not remove the cached record.
            var fatal = recorder.Capture(exception, recaptureRecoverable);
            Assert.NotEqual(evicted, fatal);
            Assert.Equal(fatal, recorder.Capture(exception, recoverable: false));
            PreviousSession();
            Assert.Equal(fatal, Assert.Single(store.Pending()).Report.ReportId);
            Assert.Equal(fatal, Assert.Single(store.RecentManagedFaults()).ReportId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndeletableExpiredOrCleanCandidateDoesNotDisableCaptureOrValidHistory(bool expired)
    {
        var history = SeedHistory();
        var stale = CrashReport.FromException(store.Session.Id, new ArgumentException());
        if (expired) stale = stale with { OccurredAt = DateTimeOffset.UtcNow.AddDays(-8) };
        store.Capture(stale);
        if (!expired) store.MarkCleanExit();
        var path = Path.Combine(store.Root, $"report-{stale.ReportId:N}.json");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var reopened = new IncidentStore(store.Root);
            Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
            Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
            Assert.DoesNotContain(reopened.Pending(), record => record.Report.ReportId == stale.ReportId);
            Assert.True(reopened.Capture(CrashReport.FromException(reopened.Session.Id, new InvalidOperationException())));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        _ = new IncidentStore(store.Root);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void UndeletableOldSessionDoesNotDisableDiagnosticsInitialization()
    {
        var path = Path.Combine(store.Root, $"session-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(store.Session with { ProcessId = int.MaxValue }));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-8));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var reopened = new IncidentStore(store.Root);
            Assert.True(reopened.Capture(CrashReport.FromException(reopened.Session.Id, new InvalidOperationException())));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        _ = new IncidentStore(store.Root);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void FailedQuotaCleanupKeepsSessionEvidenceAndBoundsVisibleReports()
    {
        var history = SeedHistory().Concat(SeedHistory()).ToArray();
        var paths = history.Select(r => Path.Combine(store.Root, $"report-{r.ReportId:N}.json")).ToArray();
        foreach (var path in paths) File.SetAttributes(path, FileAttributes.ReadOnly);
        foreach (var session in history.Select(r => r.SessionId).Distinct())
            File.SetLastWriteTimeUtc(Path.Combine(store.Root, $"session-{session:N}.json"), DateTime.UtcNow.AddDays(-10));
        try
        {
            var reopened = new IncidentStore(store.Root);
            Assert.Equal(IncidentStore.MaximumReports, reopened.Pending().Length);
            Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
            Assert.All(history, report => Assert.True(File.Exists(Path.Combine(store.Root, $"session-{report.SessionId:N}.json"))));
        }
        finally { foreach (var path in paths) File.SetAttributes(path, FileAttributes.Normal); }
        _ = new IncidentStore(store.Root);
        Assert.Equal(IncidentStore.MaximumReports, Directory.GetFiles(store.Root, "report-*.json").Length);
    }

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.None)]
    public void LockedRecoveredReportCannotPromptOrExportAfterAnUncleanExit(FileShare sharing)
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new ArgumentException();
        var id = recorder.Capture(exception, recoverable: true);
        var path = Path.Combine(store.Root, $"report-{id:N}.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, sharing))
        {
            // The UI resumed, but an external reader prevents deleting its candidate file.
            // Force-stop after that recovery must never turn the stale candidate into a fault.
            try { recorder.DiscardRecovered(exception, id); } catch (IOException) { }
            PreviousSession();
            var reopenedWhileLocked = new IncidentStore(store.Root);
            Assert.Empty(reopenedWhileLocked.Pending());
            Assert.Empty(reopenedWhileLocked.RecentManagedFaults());
            Assert.False(reopenedWhileLocked.MarkPromptPresented(id));
        }
        var reopened = new IncidentStore(store.Root);
        Assert.Empty(reopened.Pending());
        Assert.Empty(reopened.RecentManagedFaults());
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(store.Root, "recovered-*.json"));
    }

    [Fact]
    public void LockedRecoveryEvidenceIsRetainedUntilCandidateDeletionAndThenCleaned()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new ArgumentException();
        var id = recorder.Capture(exception, recoverable: true);
        var path = Path.Combine(store.Root, $"report-{id:N}.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) recorder.DiscardRecovered(exception, id);
        var marker = Assert.Single(Directory.GetFiles(store.Root, "recovered-*.json"));
        PreviousSession();
        using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var reopened = new IncidentStore(store.Root);
            Assert.Empty(reopened.Pending());
            Assert.False(File.Exists(path));
        }
        _ = new IncidentStore(store.Root);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void ReadOnlyRecoveredReportCannotHideALaterFatalFaultOrEvictHistory()
    {
        var history = SeedHistory();
        var recorder = new ManagedFaultRecorder(store);
        var exception = new ArgumentException();
        var recovered = recorder.Capture(exception, recoverable: true);
        var path = Path.Combine(store.Root, $"report-{recovered:N}.json");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Guid fatal;
        try
        {
            try { recorder.DiscardRecovered(exception, recovered); } catch (UnauthorizedAccessException) { }
            PreviousSession();
            Assert.Equal(IncidentStore.MaximumReports, new IncidentStore(store.Root).RecentManagedFaults().Length);
            Assert.All(history, report => Assert.NotNull(store.Get(report.ReportId)));
            fatal = recorder.Capture(exception, recoverable: false);
            Assert.NotEqual(recovered, fatal);
            Assert.DoesNotContain(store.Pending(), record => record.Report.ReportId == recovered);
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        var reopened = new IncidentStore(store.Root);
        Assert.Contains(reopened.Pending(), record => record.Report.ReportId == fatal);
        Assert.DoesNotContain(reopened.Pending(), record => record.Report.ReportId == recovered);
    }

    [Fact]
    public void CallbackAndSdkObservationsOfSameExceptionShareOneReport()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var first = recorder.Capture(exception, recoverable: true);
        Assert.Equal(first, recorder.Capture(exception, recoverable: true));
        Assert.Single(Directory.GetFiles(store.Root, "report-*.json"));
        recorder.DiscardRecovered(exception, first);
        Assert.Empty(Directory.GetFiles(store.Root, "report-*.json"));
    }

    [Fact]
    public void ConfirmedFatalSupersedesRecoveredCandidateBeforeUiCleanup()
    {
        var recorder = new ManagedFaultRecorder(store);
        var recovered = new ArgumentException();
        var recoveredId = recorder.Capture(recovered, recoverable: true);
        var fatalId = recorder.Capture(new InvalidOperationException(), recoverable: false);
        Assert.Null(store.Get(recoveredId));
        recorder.DiscardRecovered(recovered, recoveredId);
        PreviousSession();
        Assert.Equal(fatalId, Assert.Single(store.Pending()).Report.ReportId);
        Assert.Equal(fatalId, Assert.Single(store.RecentManagedFaults()).ReportId);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void SameExceptionConfirmedFatalCannotBeDeletedByLateCleanup(bool recoverableFirst)
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var id = recorder.Capture(exception, recoverableFirst);
        Assert.Equal(id, recorder.Capture(exception, !recoverableFirst));
        recorder.DiscardRecovered(exception, id);
        Assert.NotNull(store.Get(id));
        Assert.Single(Directory.GetFiles(store.Root, "report-*.json"));
    }

    [Fact]
    public void OldCleanupCannotDeleteRethrownExceptionCandidate()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var first = recorder.Capture(exception, recoverable: true);
        recorder.DiscardRecovered(exception, first);
        var second = recorder.Capture(exception, recoverable: true);
        Assert.NotEqual(first, second);
        recorder.DiscardRecovered(exception, first);
        Assert.NotNull(store.Get(second));
        recorder.DiscardRecovered(exception, second);
        Assert.Null(store.Get(second));
    }

    [Fact]
    public void ConcurrentObserversShareOneIdentity()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var ids = new System.Collections.Concurrent.ConcurrentBag<Guid>();
        Parallel.For(0, 16, _ => ids.Add(recorder.Capture(exception, recoverable: false)));
        Assert.Single(ids.Distinct());
        Assert.DoesNotContain(Guid.Empty, ids);
        Assert.Single(Directory.GetFiles(store.Root, "report-*.json"));
    }

    [Fact]
    public void LockedDuplicateObservationOfRecoveredExceptionCannotLeaveAPhantomCrash()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var first = recorder.Capture(exception, recoverable: true);
        Guid second;
        using (File.Open(Path.Combine(store.Root, $"report-{first:N}.json"),
                   FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = recorder.Capture(exception, recoverable: true);
            recorder.DiscardRecovered(exception, first);
            recorder.DiscardRecovered(exception, second);
        }
        PreviousSession(); // The recovered app was later killed without a clean-exit marker.
        Assert.Empty(store.Pending());
        Assert.Empty(store.RecentManagedFaults());
        Assert.Equal(first, second);
    }

    [Fact]
    public void LockedCandidateConfirmedFatalKeepsOneReportDespiteLateRecoveryCleanup()
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var first = recorder.Capture(exception, recoverable: true);
        using (File.Open(Path.Combine(store.Root, $"report-{first:N}.json"),
                   FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(first, recorder.Capture(exception, recoverable: false));
            recorder.DiscardRecovered(exception, first);
        }
        PreviousSession();
        Assert.Equal(first, Assert.Single(store.Pending()).Report.ReportId);
        Assert.Equal(first, Assert.Single(store.RecentManagedFaults()).ReportId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrInvalidCandidateCanBeRecordedAgain(bool invalid)
    {
        var recorder = new ManagedFaultRecorder(store);
        var exception = new InvalidOperationException();
        var first = recorder.Capture(exception, recoverable: true);
        var path = Path.Combine(store.Root, $"report-{first:N}.json");
        if (invalid) File.WriteAllText(path, "{invalid");
        else File.Delete(path);
        var second = recorder.Capture(exception, recoverable: false);
        Assert.NotEqual(first, second);
        recorder.DiscardRecovered(exception, first);
        PreviousSession();
        Assert.Equal(second, Assert.Single(store.Pending()).Report.ReportId);
    }

    [Fact]
    public void DistinctProvisionalReportsRemainBounded()
    {
        var recorder = new ManagedFaultRecorder(store);
        for (var i = 0; i < IncidentStore.MaximumReports + 5; i++) recorder.Capture(new Exception(), recoverable: true);
        Assert.Equal(IncidentStore.MaximumReports, Directory.GetFiles(store.Root, "report-*.json").Length);
    }

    [Theory]
    [InlineData(1)] [InlineData(15)]
    public void RecoveredCandidateCannotEvictConfirmedHistory(int count)
    {
        var history = SeedHistory();
        var recorder = new ManagedFaultRecorder(store);
        var candidates = Enumerable.Range(0, count).Select(_ => new ArgumentException())
            .Select(exception => (Exception: exception, Id: recorder.Capture(exception, recoverable: true))).ToArray();
        Assert.Equal(IncidentStore.MaximumReports, store.RecentManagedFaults().Length);
        Assert.Equal(IncidentStore.MaximumReports + Math.Min(count, IncidentStore.MaximumReports),
            Directory.GetFiles(store.Root, "report-*.json").Length);
        foreach (var candidate in candidates) recorder.DiscardRecovered(candidate.Exception, candidate.Id);
        Assert.Equal(IncidentStore.MaximumReports, store.RecentManagedFaults().Length);
        Assert.All(history, report => Assert.NotNull(store.Get(report.ReportId)));
    }

    [Fact]
    public void ConfirmedFatalReportAppliesTheHistoryLimit()
    {
        SeedHistory();
        var recorder = new ManagedFaultRecorder(store);
        var fatal = recorder.Capture(new InvalidOperationException(), recoverable: false);
        Assert.NotNull(store.Get(fatal));
        Assert.Equal(IncidentStore.MaximumReports, Directory.GetFiles(store.Root, "report-*.json").Length);
        Assert.DoesNotContain(store.Pending(), record => record.Report.ReportId == fatal);
        Assert.DoesNotContain(store.RecentManagedFaults(), report => report.ReportId == fatal);
        Assert.False(store.MarkPromptPresented(fatal));
    }

    [Fact]
    public void CleanSessionCannotEvictConfirmedHistoryAtRestart()
    {
        var history = SeedHistory();
        var candidate = CrashReport.FromException(store.Session.Id, new ArgumentException());
        Assert.True(store.Capture(candidate));
        store.MarkCleanExit();
        var reopened = new IncidentStore(store.Root);
        Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
        Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
        Assert.Null(reopened.Get(candidate.ReportId));
    }

    [Fact]
    public void FutureDatedRecordCannotEvictConfirmedHistoryAtRestart()
    {
        var history = SeedHistory();
        var invalid = CrashReport.FromException(store.Session.Id, new Exception()) with { OccurredAt = DateTimeOffset.UtcNow.AddDays(1) };
        Assert.True(store.Capture(invalid));
        PreviousSession();
        var reopened = new IncidentStore(store.Root);
        Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
        Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
        Assert.Null(reopened.Get(invalid.ReportId));
    }

    [Theory]
    [InlineData("missing")] [InlineData("corrupt")] [InlineData("mismatched-id")]
    [InlineData("invalid-pid")] [InlineData("invalid-start")] [InlineData("later-start")]
    [InlineData("living")]
    public void UnverifiedSessionCannotEvictConfirmedHistoryOrAuthorizePrompt(string scenario)
    {
        var history = SeedHistory();
        var candidate = CrashReport.FromException(store.Session.Id, new ArgumentException());
        Assert.True(store.Capture(candidate));
        var path = Path.Combine(store.Root, $"session-{store.Session.Id:N}.json");
        var session = store.Session with { ProcessId = int.MaxValue };
        switch (scenario)
        {
            case "missing": File.Delete(path); break;
            case "corrupt": File.WriteAllText(path, "{broken"); break;
            case "mismatched-id": Write(session with { Id = Guid.NewGuid() }); break;
            case "invalid-pid": Write(session with { ProcessId = -1 }); break;
            case "invalid-start": Write(session with { ProcessStartTicks = 0 }); break;
            case "later-start": Write(session with { ProcessStartTicks = candidate.OccurredAt.AddDays(1).UtcTicks }); break;
            case "living": break;
        }
        var reopened = new IncidentStore(store.Root);
        Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
        Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
        Assert.DoesNotContain(reopened.Pending(), record => record.Report.ReportId == candidate.ReportId);
        Assert.False(reopened.MarkPromptPresented(candidate.ReportId));
        void Write(CrashSession value) => File.WriteAllText(path, JsonSerializer.Serialize(value));
    }

    [Fact]
    public void UnreadableSessionDefersEvidenceWithoutLosingHistory()
    {
        var history = SeedHistory();
        var candidate = CrashReport.FromException(store.Session.Id, new ArgumentException());
        store.Capture(candidate);
        PreviousSession();
        var path = Path.Combine(store.Root, $"session-{store.Session.Id:N}.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var reopened = new IncidentStore(store.Root);
            Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
            Assert.NotNull(reopened.Get(candidate.ReportId));
            Assert.False(reopened.MarkPromptPresented(candidate.ReportId));
            Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
        }
        Assert.Contains(store.Pending(), record => record.Report.ReportId == candidate.ReportId);
    }

    [Fact]
    public void UnverifiedRecordsHaveSeparateBoundAndStillExpire()
    {
        var history = SeedHistory();
        for (var i = 0; i < IncidentStore.MaximumReports + 5; i++)
            store.Capture(CrashReport.FromException(store.Session.Id, new Exception()));
        File.Delete(Path.Combine(store.Root, $"session-{store.Session.Id:N}.json"));
        var reopened = new IncidentStore(store.Root);
        Assert.Equal(IncidentStore.MaximumReports, reopened.RecentManagedFaults().Length);
        Assert.Equal(IncidentStore.MaximumReports * 2, Directory.GetFiles(store.Root, "report-*.json").Length);
        Assert.All(history, report => Assert.NotNull(reopened.Get(report.ReportId)));
        reopened.Prune(DateTimeOffset.UtcNow.AddDays(8));
        Assert.Empty(Directory.GetFiles(store.Root, "report-*.json"));
    }

    private CrashReport[] SeedHistory()
    {
        var previous = new IncidentStore(store.Root);
        var history = Enumerable.Range(0, IncidentStore.MaximumReports)
            .Select(_ => CrashReport.FromException(previous.Session.Id, new Exception())).ToArray();
        foreach (var report in history) Assert.True(previous.Capture(report));
        File.WriteAllText(Path.Combine(store.Root, $"session-{previous.Session.Id:N}.json"),
            JsonSerializer.Serialize(previous.Session with { ProcessId = int.MaxValue }));
        return history;
    }

    private void PreviousSession() => File.WriteAllText(Path.Combine(store.Root, $"session-{store.Session.Id:N}.json"),
        JsonSerializer.Serialize(store.Session with { ProcessId = int.MaxValue }));

    public void Dispose() => Directory.Delete(store.Root, true);
}
