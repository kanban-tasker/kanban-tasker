using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IBackupPackageService
{
    Task<string> CreateBackupPackageAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null);

    Task RestoreBackupPackageAsync(string packagePath, CancellationToken cancellationToken = default);

    Task StageRestorePackageAsync(string packagePath, CancellationToken cancellationToken = default);

    Task<BackupRestoreOutcome> ApplyPendingRestoreAsync(CancellationToken cancellationToken = default);
}

public enum BackupRestoreStatus
{
    None,
    Applied,
    Failed
}

public sealed record BackupRestoreOutcome(
    BackupRestoreStatus Status,
    string Message,
    string? QuarantinePath = null);
