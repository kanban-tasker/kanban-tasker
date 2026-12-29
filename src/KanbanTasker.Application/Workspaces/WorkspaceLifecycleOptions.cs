namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceLifecycleOptions
{
    public const long MaximumExportPackageBytes = 190L * 1024 * 1024 * 1024;
    public int TombstoneRetentionDays { get; set; } = 365;
    public int ExportRetentionHours { get; set; } = 24;
    public int ExportDownloadSasMinutes { get; set; } = 15;
    public int ExportBatchSize { get; set; } = 5;
    public int ExportLockMinutes { get; set; } = 2;
    public int ExportMaxAttempts { get; set; } = 3;
    public int CleanupIntervalMinutes { get; set; } = 15;
    public int CleanupBatchSize { get; set; } = 50;
}
