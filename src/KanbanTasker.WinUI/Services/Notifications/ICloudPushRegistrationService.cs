using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Notifications;

public interface ICloudPushRegistrationService
{
    Task RegisterOrRefreshAsync(CancellationToken cancellationToken = default);
    Task UnregisterAsync(CancellationToken cancellationToken = default);
    void ClearLocalRegistrationState();
}
