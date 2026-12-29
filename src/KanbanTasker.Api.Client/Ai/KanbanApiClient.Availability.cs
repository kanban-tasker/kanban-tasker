using System.Net.Http.Json;
using System.Text.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AiAvailabilityDto> GetAiAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/ai/availability");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        request.Options.Set(ApiRequestOptions.Anonymous, true);
        request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);
        try
        {
            using var response = await httpClient.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return UnavailableRegion();
            }

            var result = await response.Content.ReadFromJsonAsync<AiAvailabilityDto>(JsonOptions, timeout.Token);
            if (result is null || string.IsNullOrWhiteSpace(result.PolicyVersion)
                || (result.Available && result.Reason is not null)
                || (!result.Available && string.IsNullOrWhiteSpace(result.Reason)))
            {
                return UnavailableRegion();
            }

            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return UnavailableRegion();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or KanbanApiUnavailableException or TimeoutException)
        {
            return UnavailableRegion();
        }
    }

    public async Task EnsureAiRegionAvailableAsync(CancellationToken cancellationToken = default)
    {
        var result = await GetAiAvailabilityAsync(cancellationToken);
        if (!result.Available)
        {
            throw new AiRegionUnavailableException(result.Reason);
        }
    }

    private static AiAvailabilityDto UnavailableRegion() => new(false, AiAvailabilityDto.Unavailable, "unknown");
}
