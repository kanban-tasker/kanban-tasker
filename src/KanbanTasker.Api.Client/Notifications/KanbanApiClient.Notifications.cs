using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<NotificationPushConfigDto?> GetNotificationPushConfigAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<NotificationPushConfigDto>("api/v1/notifications/push/config", cancellationToken);

    public async Task<IReadOnlyList<NotificationPushEndpointDto>> GetNotificationPushEndpointsAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<IReadOnlyList<NotificationPushEndpointDto>>("api/v1/notifications/push/endpoints", cancellationToken) ?? [];

    public async Task<NotificationPushEndpointDto> RegisterNotificationPushEndpointAsync(
        RegisterNotificationPushEndpointRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/notifications/push/endpoints", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<NotificationPushEndpointDto>(cancellationToken))!;
    }

    public async Task UnregisterNotificationPushEndpointAsync(
        UnregisterNotificationPushEndpointRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/notifications/push/endpoints/unregister", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteNotificationPushEndpointAsync(long endpointId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/notifications/push/endpoints/{endpointId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }
}
