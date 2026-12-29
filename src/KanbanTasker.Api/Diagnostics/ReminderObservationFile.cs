namespace KanbanTasker.Api.Diagnostics;

/// <summary>Private process-local evidence. This directory is never served by HTTP.</summary>
internal sealed class ReminderObservationFile
{
    internal const int MaximumBytes = 256 * 1024;
    private string? directory;
    internal string? FilePath => directory is null ? null : Path.Combine(directory, "attempts.safe.json");

    internal void Write(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Worker observation exceeds its fixed bound.");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        directory ??= Directory.CreateTempSubdirectory("kanban-worker-observation-").FullName;
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.WriteThrough, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath!, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
