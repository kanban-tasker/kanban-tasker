using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<AppAnnouncementDto>> GetActiveAnnouncementsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/announcements/active");
            request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                return [];
            }

            await EnsureSuccessAsync(response, cancellationToken);
            return await response.Content.ReadFromJsonAsync<IReadOnlyList<AppAnnouncementDto>>(JsonOptions, cancellationToken) ?? [];
        }
        catch (Exception ex) when (IsOptionalAnnouncementConnectivityFailure(ex, cancellationToken))
        {
            return [];
        }
    }

    public async Task DismissAnnouncementAsync(long announcementId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/announcements/{announcementId}/dismiss");
            request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                return;
            }

            await EnsureSuccessAsync(response, cancellationToken);
        }
        catch (Exception ex) when (IsOptionalAnnouncementConnectivityFailure(ex, cancellationToken))
        {
        }
    }

    private static bool IsOptionalAnnouncementConnectivityFailure(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return exception is KanbanApiUnavailableException or TimeoutException or HttpRequestException;
    }
}
