namespace KanbanTasker.Diagnostics;

public static class LocalDumpRetention
{
    public const long MaximumBytes = 32 * 1024 * 1024;
    public static void Prune(string nativeRoot, Guid currentSession, DateTimeOffset now)
    {
        if (!Directory.Exists(nativeRoot)) return;
        var files = new List<FileInfo>();
        foreach (var folder in new DirectoryInfo(nativeRoot).EnumerateDirectories().Take(1000))
        {
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !Guid.TryParseExact(folder.Name, "N", out var session) || session == currentSession) continue;
            var reports = new DirectoryInfo(Path.Combine(folder.FullName, "reports"));
            if (!reports.Exists || reports.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            files.AddRange(reports.EnumerateFiles("*.dmp").Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).Take(100));
        }
        long retained = 0;
        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (now.UtcDateTime - file.LastWriteTimeUtc > IncidentStore.Retention || file.Length > MaximumBytes - retained) file.Delete();
            else retained += file.Length;
        }
    }
}
