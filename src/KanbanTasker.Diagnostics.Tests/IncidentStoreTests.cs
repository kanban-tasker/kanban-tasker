using System.Text.Json;
using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class IncidentStoreTests
{
    private static IncidentStore Create() => new(Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N")));

    [Fact] public void TechnicalReportDoesNotSerializeMessageDataPathsOrTaskText()
    {
        var secret = "FAKE_SECRET PRIVATE_TASK_TEXT fake@example.invalid C:\\Users\\Sensitive";
        Exception exception;
        try { throw new InvalidOperationException(secret, new Exception(secret)); } catch (Exception ex) { exception = ex; }
        exception.Data[secret] = secret;
        var report = CrashReport.FromException(Guid.NewGuid(), exception);
        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain("FAKE_SECRET", json); Assert.DoesNotContain("PRIVATE_TASK", json);
        Assert.DoesNotContain("fake@", json); Assert.DoesNotContain("Sensitive", json);
        Assert.NotEmpty(report.Frames); Assert.True(ReportValidation.IsValid(report));
    }

    [Fact] public void RunningProcessCannotPromptForItsOwnFaultCandidate()
    {
        var store = Create(); store.Capture(CrashReport.FromException(store.Session.Id, new InvalidOperationException()));
        Assert.Empty(store.Pending());
    }

    [Theory] [InlineData(true, true, 0)] [InlineData(false, true, 1)] [InlineData(false, false, 0)] [InlineData(true, false, 0)]
    public void PromptRequiresBothFaultEvidenceAndNoCleanExit(bool cleanExit, bool fault, int expected)
    {
        var store = Create();
        if (fault) store.Capture(CrashReport.FromException(store.Session.Id, new InvalidOperationException()));
        WriteSession(store, cleanExit);
        Assert.Equal(expected, store.Pending().Length);
    }

    [Fact] public void SameReportCannotBeCapturedTwice()
    {
        var store = Create(); var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        Assert.True(store.Capture(report)); Assert.False(store.Capture(report));
    }

    [Fact] public void RecoveredCandidateCannotSuppressDistinctFatalReport()
    {
        var store = Create();
        var recovered = CrashReport.FromException(store.Session.Id, new ArgumentException());
        var fatal = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        Assert.True(store.Capture(recovered));
        Assert.True(store.Capture(fatal));
        store.DiscardRecoveredCandidate(recovered.ReportId);
        WriteSession(store, false);
        Assert.Equal(fatal.ReportId, Assert.Single(store.Pending()).Report.ReportId);
    }

    [Fact] public void RecentFaultKeepsOldSessionUntilTheReportExpires()
    {
        var store = Create();
        var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        store.Capture(report);
        WriteSession(store, false);
        var sessionPath = Path.Combine(store.Root, $"session-{store.Session.Id:N}.json");
        File.SetLastWriteTimeUtc(sessionPath, DateTime.UtcNow.AddDays(-10));
        var reopened = new IncidentStore(store.Root);
        Assert.Equal(report.ReportId, Assert.Single(reopened.Pending()).Report.ReportId);
        Assert.Equal(report.ReportId, Assert.Single(reopened.RecentManagedFaults()).ReportId);
        reopened.Prune(DateTimeOffset.UtcNow.AddDays(8));
        Assert.Null(reopened.Get(report.ReportId));
        Assert.False(File.Exists(sessionPath));
    }

    [Fact] public void DeclineSurvivesReopeningAndCannotBecomeApprovedOrSent()
    {
        var store = Create(); var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        store.Capture(report); WriteSession(store, false);
        Assert.True(store.Decide(report.ReportId, ReportDecision.Declined));
        var reopened = new IncidentStore(store.Root);
        Assert.Empty(reopened.Pending()); Assert.False(reopened.Decide(report.ReportId, ReportDecision.Approved));
        Assert.False(reopened.Decide(report.ReportId, ReportDecision.Sent));
    }

    [Fact] public async Task UploadWithoutConsentMakesNoRequestAndCannotMarkSent()
    {
        var store = Create(); var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException()); store.Capture(report);
        Assert.False(await new LocalConsentUploader(store).SendAsync(report.ReportId, new Uri("http://127.0.0.1:57931/reports")));
        Assert.False(store.Decide(report.ReportId, ReportDecision.Sent));
    }

    [Theory] [InlineData("https://example.com/reports")] [InlineData("http://localhost/reports")]
    [InlineData("http://127.0.0.1.example.com/reports")] [InlineData("http://secret@127.0.0.1/reports")]
    [InlineData("http://127.0.0.1/reports?token=abc")]
    public async Task PrototypeRejectsExternalOrAmbiguousUploadDestinations(string url)
    {
        var store = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => new LocalConsentUploader(store).SendAsync(Guid.NewGuid(), new Uri(url)));
    }

    [Fact] public void CorruptAndOversizedRecordsDoNotPromptOrCrashStartup()
    {
        var store = Create(); File.WriteAllText(Path.Combine(store.Root, "report-corrupt.json"), "{broken");
        File.WriteAllText(Path.Combine(store.Root, "report-huge.json"), new string('a', IncidentStore.MaximumRecordBytes + 1));
        Assert.Empty(new IncidentStore(store.Root).Pending());
    }

    [Theory] [InlineData("{broken")] [InlineData("{\"Report\":null,\"Decision\":0}")]
    public void InvalidFilesCannotHideAValidFaultOrDeleteItsSessionEvidence(string invalidJson)
    {
        var store = Create();
        try
        {
            for (var i = 0; i < 120; i++)
                File.WriteAllText(Path.Combine(store.Root, $"report-00000000-{i:D8}.json"), invalidJson);
            var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
            Assert.True(store.Capture(report));
            WriteSession(store, false);
            var sessionPath = Path.Combine(store.Root, $"session-{store.Session.Id:N}.json");
            File.SetLastWriteTimeUtc(sessionPath, DateTime.UtcNow.AddDays(-10));

            var reopened = new IncidentStore(store.Root);
            Assert.True(File.Exists(sessionPath));
            Assert.Equal(report.ReportId, Assert.Single(reopened.Pending()).Report.ReportId);
            Assert.Equal(report.ReportId, Assert.Single(reopened.RecentManagedFaults()).ReportId);
        }
        finally { Directory.Delete(store.Root, true); }
    }

    [Fact] public void OversizedHistoryIsPrunedByReportTimeRatherThanDirectoryScanOrder()
    {
        var store = Create();
        try
        {
            var reports = Enumerable.Range(0, 120).Select(_ =>
            {
                var report = CrashReport.FromException(store.Session.Id, new Exception());
                Assert.True(store.Capture(report));
                return report;
            }).ToArray();
            WriteSession(store, false);
            var expected = reports.OrderByDescending(r => r.OccurredAt).Take(IncidentStore.MaximumReports)
                .Select(r => r.ReportId).ToArray();

            var reopened = new IncidentStore(store.Root);
            Assert.Equal(IncidentStore.MaximumReports, Directory.GetFiles(store.Root, "report-*.json").Length);
            Assert.Equal(expected, reopened.RecentManagedFaults().Select(r => r.ReportId));
        }
        finally { Directory.Delete(store.Root, true); }
    }

    [Fact] public void LockedReportDefersSessionCleanupUntilItsEvidenceCanBeRead()
    {
        var store = Create();
        try
        {
            var report = CrashReport.FromException(store.Session.Id, new Exception());
            store.Capture(report);
            WriteSession(store, false);
            var sessionPath = Path.Combine(store.Root, $"session-{store.Session.Id:N}.json");
            File.SetLastWriteTimeUtc(sessionPath, DateTime.UtcNow.AddDays(-10));
            var reportPath = Path.Combine(store.Root, $"report-{report.ReportId:N}.json");
            using (File.Open(reportPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var reopened = new IncidentStore(store.Root);
                Assert.Empty(reopened.Pending());
                Assert.True(File.Exists(sessionPath));
            }
            var readable = new IncidentStore(store.Root);
            Assert.Equal(report.ReportId, Assert.Single(readable.Pending()).Report.ReportId);
            readable.Prune(DateTimeOffset.UtcNow.AddDays(8));
            Assert.False(File.Exists(sessionPath));
        }
        finally { Directory.Delete(store.Root, true); }
    }

    [Fact] public void OldRecordsExpire()
    {
        var store = Create(); var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        store.Capture(report with { OccurredAt = DateTimeOffset.UtcNow.AddDays(-8) });
        store.Prune(DateTimeOffset.UtcNow); Assert.Null(store.Get(report.ReportId));
    }

    [Theory] [InlineData("{\"Report\":null,\"Decision\":0}")] [InlineData("{\"Decision\":0}")]
    public void StructurallyValidJsonWithoutValidReportCannotPrompt(string json)
    {
        var store = Create();
        File.WriteAllText(Path.Combine(store.Root, $"report-{Guid.NewGuid():N}.json"), json);
        Assert.Empty(new IncidentStore(store.Root).Pending());
    }

    [Theory] [InlineData("fake@example.invalid")] [InlineData("2.0.4.0 token=SECRET")]
    public void ServerSchemaRejectsUnexpectedTextInVersion(string value)
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException());
        Assert.False(ReportValidation.IsValid(report with { AppVersion = value }));
    }

    [Fact] public void UnknownJsonFieldsAreRejected()
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new InvalidOperationException());
        var json = JsonSerializer.Serialize(report).TrimEnd('}') + ",\"token\":\"SECRET\"}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CrashReport>(json));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")] [InlineData("System.Exception[broken")]
    [InlineData("\0")] [InlineData("System.String")]
    public void InvalidExceptionTypesAreRejectedWithoutDisablingExistingReports(string? exceptionType)
    {
        var store = Create();
        var valid = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        store.Capture(valid);
        WriteSession(store, false);
        var invalid = valid with { ReportId = Guid.NewGuid(), ExceptionType = exceptionType! };
        File.WriteAllText(Path.Combine(store.Root, $"report-{invalid.ReportId:N}.json"),
            JsonSerializer.Serialize(new ReportRecord(invalid, ReportDecision.AwaitingConsent)));
        Assert.False(ReportValidation.IsValid(invalid));
        Assert.Equal(valid.ReportId, Assert.Single(new IncidentStore(store.Root).Pending()).Report.ReportId);
    }

    [Theory]
    [InlineData(0)] [InlineData(0x04000001)] [InlineData(0x06000000)] [InlineData(-1)]
    public void FramesRequireNonemptyMethodDefinitionTokens(int token)
    {
        var report = CrashReport.FromException(Guid.NewGuid(), new Exception()) with
        { Frames = [new TechnicalFrame(Guid.NewGuid(), token, 0)] };
        Assert.False(ReportValidation.IsValid(report));
    }

    [Fact] public void ArbitraryFileCannotBeTreatedAsNativeFault()
    {
        var path = Path.Combine(Create().Root, "not-a-dump.dmp"); File.WriteAllBytes(path, new byte[256]);
        Assert.Throws<InvalidDataException>(() => NativeDumpReader.ReadSummary(path, Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact] public void NestedFrameCannotSmuggleAdditionalFields()
    {
        var json = "{\"ModuleId\":\"" + Guid.NewGuid() + "\",\"MethodToken\":1,\"IlOffset\":0,\"taskText\":\"PRIVATE\"}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TechnicalFrame>(json));
    }

    [Fact] public void TruncatedDumpCannotAuthorizePrompt()
    {
        var path = Path.Combine(Create().Root, "truncated.dmp");
        using (var writer = new BinaryWriter(File.Create(path)))
        { writer.Write(0x504d444d); writer.Write(0); writer.Write(1); writer.Write(uint.MaxValue); writer.Write(new byte[64]); }
        Assert.Throws<InvalidDataException>(() => NativeDumpReader.ReadSummary(path, Guid.NewGuid(), Guid.NewGuid()));
    }

    private static void WriteSession(IncidentStore store, bool clean) => File.WriteAllText(
        Path.Combine(store.Root, $"session-{store.Session.Id:N}.json"),
        JsonSerializer.Serialize(store.Session with { ProcessId = int.MaxValue, CleanExit = clean }));
}
