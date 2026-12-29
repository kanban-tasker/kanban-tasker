using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

[CollectionDefinition(nameof(ConsentTransportTests), DisableParallelization = true)]
public sealed class ConsentTransportCollection { }

[Collection(nameof(ConsentTransportTests))]
public sealed class ConsentTransportTests
{
    [Theory] [InlineData("wrong-receipt")] [InlineData("invalid-json")] [InlineData("oversized-receipt")]
    public async Task InvalidSuccessfulResponseDoesNotAcknowledgeDelivery(string responseKind)
    {
        using var receiver = new HttpListener();
        using var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        receiver.Prefixes.Add($"http://127.0.0.1:{port}/"); receiver.Start();
        var store = new IncidentStore(Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N")));
        var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException());
        store.Capture(report); store.Decide(report.ReportId, ReportDecision.Approved);
        var response = responseKind switch
        {
            "wrong-receipt" => JsonSerializer.Serialize(new LocalConsentUploader.Receipt(Guid.NewGuid())),
            "oversized-receipt" => new string('a', 4097),
            _ => "{invalid"
        };
        async Task ServeAsync()
        {
            var context = await receiver.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var request = new StreamReader(context.Request.InputStream); await request.ReadToEndAsync();
            context.Response.Close(System.Text.Encoding.UTF8.GetBytes(response), willBlock: true);
        }
        var serving = ServeAsync();
        Assert.False(await new LocalConsentUploader(store).SendAsync(report.ReportId, new Uri($"http://127.0.0.1:{port}/reports/")));
        await serving; Assert.Equal(ReportDecision.Approved, store.Get(report.ReportId)!.Decision);
    }

    [Theory] [InlineData(200, true)] [InlineData(503, false)] [InlineData(429, false)] [InlineData(302, false)]
    public async Task OnlySuccessfulMatchingReceiptMarksApprovedReportSent(int status, bool sent)
    {
        using var receiver = new HttpListener();
        using var portProbe = new TcpListener(IPAddress.Loopback, 0); portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port; portProbe.Stop();
        var endpoint = new Uri($"http://127.0.0.1:{port}/reports/");
        receiver.Prefixes.Add($"http://127.0.0.1:{port}/"); receiver.Start();
        var store = new IncidentStore(Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N")));
        var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException("FAKE_TOKEN"));
        store.Capture(report); store.Decide(report.ReportId, ReportDecision.Approved);
        var receipt = JsonSerializer.SerializeToUtf8Bytes(new LocalConsentUploader.Receipt(report.ReportId));
        async Task ReceiveAsync()
        {
            var context = await receiver.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var reader = new StreamReader(context.Request.InputStream);
            var body = await reader.ReadToEndAsync();
            Assert.DoesNotContain("FAKE_TOKEN", body);
            Assert.Equal(report.ReportId.ToString("N"), context.Request.Headers["Idempotency-Key"]);
            context.Response.StatusCode = status;
            if (status == 302) context.Response.RedirectLocation = "https://example.invalid/must-not-follow";
            // The uploader can dispose non-2xx responses as soon as it sees the headers.
            // Send a bounded, complete reply instead of closing a chunked reply later.
            context.Response.Close(receipt, willBlock: true);
        }
        var receiving = ReceiveAsync();
        var result = await new LocalConsentUploader(store).SendAsync(report.ReportId, endpoint);
        await receiving;
        Assert.Equal(sent, result);
        Assert.Equal(sent ? ReportDecision.Sent : ReportDecision.Approved, store.Get(report.ReportId)!.Decision);
    }

    [Fact] public void RecoveredXamlCandidateCannotBecomeCrashAfterSubsequentAbruptExit()
    {
        var store = new IncidentStore(Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N")));
        var report = CrashReport.FromException(store.Session.Id, new InvalidOperationException()); store.Capture(report);
        store.DiscardRecoveredCandidate(report.ReportId);
        File.WriteAllText(Path.Combine(store.Root, $"session-{store.Session.Id:N}.json"), JsonSerializer.Serialize(store.Session with { ProcessId = int.MaxValue }));
        Assert.Empty(new IncidentStore(store.Root).Pending());
    }

    [Fact] public void RawDumpRetentionIsBoundedAndDoesNotTouchUnrelatedOrCurrentSessionFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "KanbanCrashPrototypeTests", Guid.NewGuid().ToString("N"));
        var old = Path.Combine(root, Guid.NewGuid().ToString("N"), "reports"); Directory.CreateDirectory(old);
        var stale = Path.Combine(old, "stale.dmp"); File.WriteAllText(stale, "FAKE_MEMORY"); File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-8));
        var current = Guid.NewGuid(); var active = Path.Combine(root, current.ToString("N"), "reports"); Directory.CreateDirectory(active);
        File.WriteAllText(Path.Combine(active, "active.dmp"), "FAKE_MEMORY");
        var unrelated = Path.Combine(root, "unrelated"); Directory.CreateDirectory(unrelated); File.WriteAllText(Path.Combine(unrelated, "keep.dmp"), "keep");
        LocalDumpRetention.Prune(root, current, DateTimeOffset.UtcNow);
        Assert.False(File.Exists(stale)); Assert.True(File.Exists(Path.Combine(active, "active.dmp"))); Assert.True(File.Exists(Path.Combine(unrelated, "keep.dmp")));
    }
}
