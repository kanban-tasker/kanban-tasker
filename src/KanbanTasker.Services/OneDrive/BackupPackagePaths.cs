using System;
using System.IO;

namespace KanbanTasker.Services.OneDrive;

public sealed record BackupPackagePaths(
    string AppDataRoot,
    string WorkingRoot,
    string RestoreRoot)
{
    public string PendingRestorePackagePath => Path.Combine(RestoreRoot, "pending-restore.zip");

    public static BackupPackagePaths CreateDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new BackupPackagePaths(
            Path.Combine(localAppData, "KanbanTaskerCommunity"),
            Path.Combine(Path.GetTempPath(), "KanbanTaskerCommunityBackup"),
            Path.Combine(localAppData, "KanbanTaskerCommunityRestore"));
    }
}
