using System.Text.Json;

namespace KanbanTasker.Diagnostics;

public enum InboxResult { Accepted, Duplicate, Conflict, Full }

/// <summary>Bounded, single-process loopback receiver storage. Not a hosted multi-instance store.</summary>
public sealed class LocalReportInbox
{
    public const int MaximumReports = 1000;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private readonly object gate = new();
    private readonly string root;

    public LocalReportInbox(string root)
    {
        this.root = Path.GetFullPath(root);
        Directory.CreateDirectory(this.root);
    }

    public InboxResult Accept(CrashReport report, DateTimeOffset now)
    {
        if (!ReportValidation.IsValid(report)) throw new ArgumentException("Invalid technical report.", nameof(report));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(report);
        if (bytes.Length > 16384) throw new ArgumentException("Report exceeds intake limit.", nameof(report));
        var path = Path.Combine(root, report.ReportId.ToString("N") + ".json");
        lock (gate)
        {
            var files = OwnedFiles().ToArray();
            foreach (var file in files)
                if (now.UtcDateTime - File.GetLastWriteTimeUtc(file) > Retention) File.Delete(file);
            if (File.Exists(path))
                return File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes) ? InboxResult.Duplicate : InboxResult.Conflict;
            if (OwnedFiles().Take(MaximumReports).Count() >= MaximumReports) return InboxResult.Full;
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                { stream.Write(bytes); stream.Flush(true); }
                File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return InboxResult.Accepted;
        }
    }

    private IEnumerable<string> OwnedFiles() => Directory.EnumerateFiles(root, "*.json")
        .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);
}
