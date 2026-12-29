using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface ILocalBackupSnapshotProvider
{
    Task CreateSnapshotAsync(
        string liveAppDataRoot,
        string stagingRoot,
        CancellationToken cancellationToken = default);

    Task ValidateSnapshotAsync(
        string extractedRoot,
        CancellationToken cancellationToken = default);
}
