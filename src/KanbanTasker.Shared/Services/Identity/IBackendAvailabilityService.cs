using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IBackendAvailabilityService
{
    bool IsCloudMode { get; }

    Task<BackendAvailabilitySnapshot> CheckAsync(CancellationToken cancellationToken = default);
}
