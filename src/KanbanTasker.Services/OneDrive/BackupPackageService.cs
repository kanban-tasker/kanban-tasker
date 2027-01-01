using System.IO.Compression;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.OneDrive;

public sealed class BackupPackageService : IBackupPackageService
{
    private static readonly TimeSpan AbandonedArtifactAge = TimeSpan.FromHours(24);

    private readonly ILocalBackupSnapshotProvider _snapshotProvider;
    private readonly BackupPackagePaths _paths;

    public BackupPackageService(
        ILocalBackupSnapshotProvider snapshotProvider,
        BackupPackagePaths paths)
    {
        _snapshotProvider = snapshotProvider;
        _paths = paths;
    }

    public async Task<string> CreateBackupPackageAsync(
        CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        PruneAbandonedArtifacts();
        Directory.CreateDirectory(_paths.AppDataRoot);
        Directory.CreateDirectory(_paths.WorkingRoot);

        var id = Guid.NewGuid().ToString("N");
        var packagePath = Path.Combine(_paths.WorkingRoot, $"kanban-tasker-backup-{id}.zip");
        var stagingRoot = Path.Combine(_paths.WorkingRoot, $"snapshot-{id}");

        try
        {
            progress?.Report("Creating a consistent local workspace snapshot...");
            await _snapshotProvider.CreateSnapshotAsync(_paths.AppDataRoot, stagingRoot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report("Creating backup package...");
            await ZipFile.CreateFromDirectoryAsync(stagingRoot, packagePath, CompressionLevel.Fastest,
                includeBaseDirectory: false, cancellationToken: cancellationToken);
            return packagePath;
        }
        catch
        {
            DeleteFileBestEffort(packagePath);
            throw;
        }
        finally
        {
            DeleteDirectoryBestEffort(stagingRoot);
        }
    }

    public async Task RestoreBackupPackageAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            throw new FileNotFoundException("Backup package not found.", packagePath);
        }

        var result = await ValidateAndApplyAsync(packagePath, quarantineOnFailure: false, cancellationToken);
        if (result.Status == BackupRestoreStatus.Failed)
        {
            throw new InvalidDataException(result.Message);
        }
    }

    public async Task StageRestorePackageAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            throw new FileNotFoundException("Backup package not found.", packagePath);
        }

        Directory.CreateDirectory(_paths.RestoreRoot);
        var temporaryPath = Path.Combine(_paths.RestoreRoot, $"pending-restore-{Guid.NewGuid():N}.tmp");
        try
        {
            await CopyFileAsync(packagePath, temporaryPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _paths.PendingRestorePackagePath, overwrite: true);
        }
        finally
        {
            DeleteFileBestEffort(temporaryPath);
        }
    }

    public async Task<BackupRestoreOutcome> ApplyPendingRestoreAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.PendingRestorePackagePath))
        {
            return new BackupRestoreOutcome(BackupRestoreStatus.None, "No pending restore package was found.");
        }

        return await ValidateAndApplyAsync(
            _paths.PendingRestorePackagePath,
            quarantineOnFailure: true,
            cancellationToken);
    }

    private async Task<BackupRestoreOutcome> ValidateAndApplyAsync(
        string packagePath,
        bool quarantineOnFailure,
        CancellationToken cancellationToken)
    {
        PruneAbandonedArtifacts();
        var appDataParent = Path.GetDirectoryName(Path.GetFullPath(_paths.AppDataRoot))
            ?? throw new InvalidOperationException("The app-data directory has no parent directory.");
        Directory.CreateDirectory(appDataParent);

        var extractedRoot = Path.Combine(appDataParent, $"KanbanTasker-restore-stage-{Guid.NewGuid():N}");
        try
        {
            ExtractSafely(packagePath, extractedRoot, cancellationToken);
            await _snapshotProvider.ValidateSnapshotAsync(extractedRoot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ApplyValidatedDirectory(extractedRoot);

            if (PathsEqual(packagePath, _paths.PendingRestorePackagePath))
            {
                File.Delete(packagePath);
            }

            return new BackupRestoreOutcome(
                BackupRestoreStatus.Applied,
                "The OneDrive backup was validated and restored successfully.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var quarantinePath = quarantineOnFailure ? QuarantinePackage(packagePath) : null;
            return new BackupRestoreOutcome(
                BackupRestoreStatus.Failed,
                $"The backup was not applied because it could not be validated or restored safely. {ex.Message}",
                quarantinePath);
        }
        finally
        {
            DeleteDirectoryBestEffort(extractedRoot);
        }
    }

    private void ApplyValidatedDirectory(string extractedRoot)
    {
        var appDataRoot = Path.GetFullPath(_paths.AppDataRoot);
        var parent = Path.GetDirectoryName(appDataRoot)!;
        var safetyRoot = Path.Combine(
            parent,
            $"KanbanTasker-restore-safety-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        var movedLiveData = false;

        try
        {
            if (Directory.Exists(appDataRoot))
            {
                Directory.Move(appDataRoot, safetyRoot);
                movedLiveData = true;
            }

            Directory.Move(extractedRoot, appDataRoot);
        }
        catch
        {
            if (!Directory.Exists(appDataRoot) && movedLiveData && Directory.Exists(safetyRoot))
            {
                Directory.Move(safetyRoot, appDataRoot);
            }

            throw;
        }
    }

    private static void ExtractSafely(string packagePath, string destinationRoot, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationRoot);
        var normalizedRoot = Path.GetFullPath(destinationRoot) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(packagePath);
        if (archive.Entries.Count == 0)
        {
            throw new InvalidDataException("The backup archive is empty.");
        }

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destinationPath = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName));
            if (!destinationPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The backup archive contains an unsafe path.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            entry.ExtractToFile(destinationPath, overwrite: false);
        }
    }

    private string? QuarantinePackage(string packagePath)
    {
        try
        {
            if (!File.Exists(packagePath))
            {
                return null;
            }

            var quarantineRoot = Path.Combine(_paths.RestoreRoot, "quarantine");
            Directory.CreateDirectory(quarantineRoot);
            var quarantinePath = Path.Combine(
                quarantineRoot,
                $"invalid-backup-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            File.Move(packagePath, quarantinePath);
            return quarantinePath;
        }
        catch
        {
            return null;
        }
    }

    private void PruneAbandonedArtifacts()
    {
        PruneDirectoryChildren(_paths.WorkingRoot, "snapshot-*");
        PruneFiles(_paths.WorkingRoot, "kanban-tasker-backup-*.zip");
        PruneFiles(Path.GetTempPath(), "kanban-tasker-restore-*.zip");

        var appDataParent = Path.GetDirectoryName(Path.GetFullPath(_paths.AppDataRoot));
        if (!string.IsNullOrWhiteSpace(appDataParent))
        {
            PruneDirectoryChildren(appDataParent, "KanbanTasker-restore-stage-*");
        }

        PruneFiles(_paths.RestoreRoot, "pending-restore-*.tmp");
    }

    private static void PruneDirectoryChildren(string root, string pattern)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var path in Directory.EnumerateDirectories(root, pattern, SearchOption.TopDirectoryOnly))
        {
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(path) > AbandonedArtifactAge)
            {
                DeleteDirectoryBestEffort(path);
            }
        }
    }

    private static void PruneFiles(string root, string pattern)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly))
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > AbandonedArtifactAge)
            {
                DeleteFileBestEffort(path);
            }
        }
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static void DeleteFileBestEffort(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void DeleteDirectoryBestEffort(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
