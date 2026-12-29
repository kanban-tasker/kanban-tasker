using System.Diagnostics;
using System.Text.Json;

namespace KanbanTasker.Diagnostics;

/// <summary>Local-only diagnostic persistence. A captured fault is required; an unclean exit alone is never a report.</summary>
public sealed class IncidentStore
{
    public const int MaximumReports = 10;
    public const int MaximumRecordBytes = 32768;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private readonly object gate = new();
    public string Root { get; }
    public CrashSession Session { get; }
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public IncidentStore(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        using var process = Process.GetCurrentProcess();
        Session = new(Guid.NewGuid(), process.Id, process.StartTime.ToUniversalTime().Ticks, false);
        WriteAtomic(SessionPath(Session.Id), Session);
        Prune(DateTimeOffset.UtcNow);
    }

    public bool Capture(CrashReport report)
    {
        lock (gate)
        {
            if (report.SessionId != Session.Id || !ReportValidation.IsValid(report)) return false;
            // Distinct exceptions can occur before the UI has discarded a recovered candidate.
            // ManagedFaultRecorder deduplicates observations of the same exception object.
            if (Get(report.ReportId) is not null) return false;
            WriteAtomic(RecordPath(report.ReportId), new ReportRecord(report, ReportDecision.AwaitingConsent));
            return true;
        }
    }

    public bool ImportNative(CrashReport report)
    {
        lock (gate)
        {
            if (!ReportValidation.IsValid(report) || DateTimeOffset.UtcNow - report.OccurredAt > Retention) return false;
            var session = Read<CrashSession>(SessionPath(report.SessionId));
            if (session is null || session.CleanExit || IsAlive(session) || Records().Any(r => r.Report.SessionId == session.Id)) return false;
            WriteAtomic(RecordPath(report.ReportId), new ReportRecord(report, ReportDecision.AwaitingConsent));
            return true;
        }
    }

    public void MarkCleanExit() => WriteAtomic(SessionPath(Session.Id), Session with { CleanExit = true });

    public void DiscardRecoveredCandidate(Guid id)
    {
        lock (gate)
        {
            var record = Get(id);
            if (record is not null && (record.Report.SessionId != Session.Id || record.Decision != ReportDecision.AwaitingConsent)) return;
            if (record is null && !PathMayExist(RecordPath(id))) return;
            // A locked file can also make Get return null. Record recovery separately rather
            // than letting that stale candidate become a crash after a later forced exit.
            // Including the current session in the marker cannot suppress another session.
            if (record is null || !TryDelete(RecordPath(id)))
                WriteAtomic(RecoveryPath(Session.Id, id), true);
        }
    }

    public ReportRecord[] Pending()
    {
        lock (gate)
        {
            return Records().Where(r => IsRetained(r.Report) && r.Decision == ReportDecision.AwaitingConsent &&
                r.PromptedAt is null && IsPreviousFault(r.Report))
                .OrderByDescending(r => r.Report.OccurredAt).Take(MaximumReports)
                .OrderBy(r => r.Report.OccurredAt).ToArray();
        }
    }

    public ReportRecord? Get(Guid id) => ReadRecord(RecordPath(id));
    internal bool HasRecordedCandidate(Guid id)
    {
        var path = RecordPath(id);
        var record = ReadRecord(path, out var unavailable);
        // Preserve an already captured exception's identity through a temporary read lock.
        // Replacing it would strand the first record outside its queued recovery cleanup.
        return record is not null || (unavailable && PathMayExist(path));
    }

    internal bool IsRecoveredCandidate(Guid id) => PathMayExist(RecoveryPath(Session.Id, id));
    public ReportRecord[] Approved() => Records().Where(r => IsRetained(r.Report) && r.Decision == ReportDecision.Approved).ToArray();
    public static bool IsRetained(CrashReport report)
    {
        var age = DateTimeOffset.UtcNow - report.OccurredAt;
        return age >= TimeSpan.Zero && age <= Retention;
    }

    // Persist before opening optional UI. Dismissing it or a UI failure must not create a prompt loop.
    public bool MarkPromptPresented(Guid id)
    {
        lock (gate)
        {
            var record = Pending().FirstOrDefault(r => r.Report.ReportId == id);
            if (record is null) return false;
            WriteAtomic(RecordPath(id), record with { PromptedAt = DateTimeOffset.UtcNow });
            return true;
        }
    }

    public CrashReport[] RecentManagedFaults()
    {
        lock (gate)
        {
            return Records().Where(r => r.Report.Backend == CaptureBackend.ManagedSdk &&
                    IsRetained(r.Report) && IsPreviousFault(r.Report))
                .OrderByDescending(r => r.Report.OccurredAt).Take(MaximumReports).Select(r => r.Report).ToArray();
        }
    }

    public bool Decide(Guid id, ReportDecision decision)
    {
        lock (gate)
        {
            var current = Get(id);
            if (current is null) return false;
            var allowed = (current.Decision, decision) switch
            {
                (ReportDecision.AwaitingConsent, ReportDecision.Approved or ReportDecision.Declined) => true,
                (ReportDecision.Approved, ReportDecision.Sent or ReportDecision.Declined) => true,
                _ => false
            };
            if (!allowed) return false;
            WriteAtomic(RecordPath(id), current with { Decision = decision,
                ApprovedAt = decision == ReportDecision.Approved ? DateTimeOffset.UtcNow : current.ApprovedAt });
            return true;
        }
    }

    public void Prune(DateTimeOffset now) => Prune(now, null);

    // The recorder may retain a confirmed terminal fault before its process exits.
    // This affects storage only; prompting/export still require a terminated session.
    internal void Prune(DateTimeOffset now, Guid? terminalReportId)
    {
        // Optional maintenance must not disable capture when old files or directory
        // enumeration are temporarily unavailable. Writes still report their own failure.
        try { PruneCore(now, terminalReportId); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void PruneCore(DateTimeOffset now, Guid? terminalReportId)
    {
        lock (gate)
        {
            var unreadableReports = false;
            var records = Records(() => unreadableReports = true).OrderByDescending(r => r.Report.OccurredAt).ToArray();
            var retainedSessions = new HashSet<Guid>();
            var retainedHistory = 0;
            var retainedUnverified = 0;
            foreach (var record in records)
            {
                if (HasRecoveryEvidence(record.Report))
                {
                    // Keep the negative evidence until the candidate itself is gone.
                    if (TryDelete(RecordPath(record.Report.ReportId)))
                        TryDelete(RecoveryPath(record.Report.SessionId, record.Report.ReportId));
                    continue;
                }
                var session = Read<CrashSession>(SessionPath(record.Report.SessionId));
                var age = now - record.Report.OccurredAt;
                var verified = IsPreviousFault(record.Report, session) ||
                    (record.Report.ReportId == terminalReportId && record.Report.SessionId == Session.Id &&
                     HasMatchingSessionEvidence(record.Report, session));
                var quotaFull = verified ? retainedHistory >= MaximumReports : retainedUnverified >= MaximumReports;
                if (session?.CleanExit == true || age < TimeSpan.Zero || age > Retention || quotaFull)
                {
                    if (!TryDelete(RecordPath(record.Report.ReportId))) retainedSessions.Add(record.Report.SessionId);
                    continue;
                }
                // Missing/temporarily unreadable evidence must neither evict real history nor
                // be lost immediately. Keep a separately bounded, non-promptable set for retry.
                if (verified) retainedHistory++;
                else retainedUnverified++;
                retainedSessions.Add(record.Report.SessionId);
            }
            // A locked/inaccessible record may still reference any old session. Defer session
            // cleanup until a complete read proves it orphaned; retry on a later prune.
            PruneRecoveryEvidence();
            if (unreadableReports) return;
            foreach (var path in Directory.EnumerateFiles(Root, "session-*.json").Take(1000))
            {
                var session = Read<CrashSession>(path);
                if (session is not null && !retainedSessions.Contains(session.Id) &&
                    now.UtcDateTime - File.GetLastWriteTimeUtc(path) > Retention && !IsAlive(session)) TryDelete(path);
            }
        }
    }

    private bool IsPreviousFault(CrashReport report) =>
        IsPreviousFault(report, Read<CrashSession>(SessionPath(report.SessionId)));

    private static bool HasMatchingSessionEvidence(CrashReport report, CrashSession? session) =>
        session is not null && session.Id == report.SessionId && session.ProcessId > 0 &&
            session.ProcessStartTicks > 0 && session.ProcessStartTicks <= report.OccurredAt.UtcTicks &&
            !session.CleanExit;

    private bool IsPreviousFault(CrashReport report, CrashSession? session) =>
        !HasRecoveryEvidence(report) && HasMatchingSessionEvidence(report, session) && !IsAlive(session!);

    private bool HasRecoveryEvidence(CrashReport report) => PathMayExist(RecoveryPath(report.SessionId, report.ReportId));

    private static bool PathMayExist(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; } // Unknown recovery evidence: do not prompt/export.
        catch (UnauthorizedAccessException) { return true; }
    }

    private void PruneRecoveryEvidence()
    {
        foreach (var path in Directory.EnumerateFiles(Root, "recovered-*.json"))
        {
            var parts = Path.GetFileNameWithoutExtension(path).Split('-');
            if (parts.Length == 3 && Guid.TryParseExact(parts[1], "N", out _) &&
                Guid.TryParseExact(parts[2], "N", out var reportId) && !PathMayExist(RecordPath(reportId))) TryDelete(path);
        }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsAlive(CrashSession session)
    {
        try
        {
            using var process = Process.GetProcessById(session.ProcessId);
            return process.StartTime.ToUniversalTime().Ticks == session.ProcessStartTicks;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // Unknown: defer the prompt.
    }

    // Pruning/session cleanup needs the complete valid history. A raw file-count cap lets
    // malformed files hide real reports and makes their still-needed session look orphaned.
    // Individual reads stay size-bounded; retention and export apply their own record quotas.
    private IEnumerable<ReportRecord> Records(Action? onUnavailable = null)
    {
        foreach (var path in Directory.EnumerateFiles(Root, "report-*.json"))
        {
            var record = ReadRecord(path, out var unavailable);
            if (unavailable) onUnavailable?.Invoke();
            if (record is not null) yield return record;
        }
    }

    private static ReportRecord? ReadRecord(string path) => ReadRecord(path, out _);

    private static ReportRecord? ReadRecord(string path, out bool unavailable)
    {
        var record = Read<ReportRecord>(path, out unavailable);
        return record is not null && ReportValidation.IsValid(record.Report) && Enum.IsDefined(record.Decision) &&
            Path.GetFileName(path) == $"report-{record.Report.ReportId:N}.json" ? record : null;
    }
    private string RecordPath(Guid id) => Path.Combine(Root, $"report-{id:N}.json");
    private string SessionPath(Guid id) => Path.Combine(Root, $"session-{id:N}.json");
    private string RecoveryPath(Guid sessionId, Guid reportId) => Path.Combine(Root, $"recovered-{sessionId:N}-{reportId:N}.json");
    private static T? Read<T>(string path) => Read<T>(path, out _);

    private static T? Read<T>(string path, out bool unavailable)
    {
        unavailable = false;
        try
        {
            if (!File.Exists(path)) { unavailable = true; return default; }
            if (new FileInfo(path).Length > MaximumRecordBytes) return default;
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path));
        }
        catch (IOException) { unavailable = true; return default; }
        catch (JsonException) { return default; }
        catch (UnauthorizedAccessException) { unavailable = true; return default; }
    }

    private static void WriteAtomic<T>(string path, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        if (bytes.Length > MaximumRecordBytes) throw new InvalidDataException("Report exceeds the local limit.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
