namespace KanbanTasker.Application.Attachments;

public sealed class AttachmentOptions
{
    // A validated self-hosted policy may explicitly opt out of account quotas.
    // Keep this out of the configuration binder and retain legacy fallbacks for
    // managed hosts and local clients that have no independent profile.
    internal bool UncappedAccount { get; private set; }
    internal bool CheckInstallationOnImport { get; private set; }

    public void ApplyIndependentLimits(long fileBytes, long accountBytes, long installationBytes)
    {
        MaxFileSizeBytes = fileBytes == 0 ? AttachmentStorageLimits.MaxTransferBytes : fileBytes;
        AccountQuotaBytes = accountBytes;
        InstallationQuotaBytes = installationBytes;
        UncappedAccount = accountBytes == 0;
        CheckInstallationOnImport = installationBytes > 0;
    }

    public long MaxFileSizeBytes { get; set; } = 150L * 1024 * 1024;

    public long SingleUploadThresholdBytes { get; set; } = 16L * 1024 * 1024;

    public int BlockUploadBlockSizeBytes { get; set; } = 8 * 1024 * 1024;

    public int BlockUploadConcurrency { get; set; } = 2;

    // Logical bytes in active and reserved task attachments, across all accounts.
    public long InstallationQuotaBytes { get; set; }

    public long AccountQuotaBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    public long WorkspaceQuotaBytes { get; set; } = 0;

    public int SasTtlMinutes { get; set; } = 15;

    public AttachmentBlobDeletionCleanupOptions BlobDeletionCleanup { get; set; } = new();

    public string[] BlockedExtensions { get; set; } =
    [
        ".bat",
        ".cmd",
        ".com",
        ".exe",
        ".jar",
        ".js",
        ".msi",
        ".ps1",
        ".scr",
        ".vbs"
    ];
}

public sealed class AttachmentBlobDeletionCleanupOptions
{
    public bool Enabled { get; set; } = true;

    public int IntervalMinutes { get; set; } = 5;

    public int BatchSize { get; set; } = 25;

    public int LockMinutes { get; set; } = 2;

    public int MaxAttempts { get; set; } = 10;
}
