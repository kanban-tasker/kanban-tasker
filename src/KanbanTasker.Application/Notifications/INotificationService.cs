using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Notifications;

public interface INotificationService
{
    NotificationPushConfigDto GetPushConfig();
    Task<IReadOnlyList<NotificationPushEndpointDto>> GetPushEndpointsAsync(CancellationToken cancellationToken = default);
    Task<NotificationPushEndpointDto> RegisterPushEndpointAsync(RegisterNotificationPushEndpointRequestDto request, CancellationToken cancellationToken = default);
    Task UnregisterPushEndpointAsync(UnregisterNotificationPushEndpointRequestDto request, CancellationToken cancellationToken = default);
    Task DeletePushEndpointAsync(long endpointId, CancellationToken cancellationToken = default);
    Task<NotificationPreferencesDto> GetPreferencesAsync(CancellationToken cancellationToken = default);
    Task<NotificationPreferencesDto> UpdatePreferencesAsync(UpdateNotificationPreferencesRequestDto request, CancellationToken cancellationToken = default);
}
