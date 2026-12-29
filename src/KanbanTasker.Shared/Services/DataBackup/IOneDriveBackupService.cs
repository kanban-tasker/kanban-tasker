using System;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IOneDriveBackupService
{
    Task<BackupMetadata?> GetBackupMetadataAsync(CancellationToken cancellationToken = default);
    Task BackupAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null);
    Task RestoreAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null);
    Task DeleteBackupAsync(CancellationToken cancellationToken = default);
}
