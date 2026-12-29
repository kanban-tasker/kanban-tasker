using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<SchedulePageReadResult> GetSchedulePageAsync(AgendaQuery query, PageRequest page, Guid? projectionId = null,
        CancellationToken cancellationToken = default, string? accountAccessToken = null, ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        var paging = BuildQuery(new Dictionary<string, object?>
        {
            ["pageSize"] = page.PageSize,
            ["cursor"] = page.Cursor,
            ["projectionId"] = projectionId,
            ["anchorOccurrenceOrdinal"] = occurrenceSeek?.AnchorOccurrenceOrdinal,
            ["beforeOccurrenceOrdinal"] = occurrenceSeek?.BeforeOccurrenceOrdinal,
            ["collectionVersion"] = occurrenceSeek?.CollectionVersion
        });
        var path = $"api/v1/agenda/schedule{BuildAgendaQuery(query, includeTimeZone: true)}&{paging.TrimStart('?')}";
        using var response = await SendAccountRequestAsync(HttpMethod.Get, path, null, accountAccessToken, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.UnprocessableEntity)
        {
            var preparation = await response.Content.ReadFromJsonAsync<ScheduleProjectionStatusDto>(JsonOptions, cancellationToken);
            var expectedStatus = response.StatusCode == HttpStatusCode.Accepted
                ? preparation?.Status is "queued" or "processing"
                : preparation?.Status == "failed";
            if (preparation is not null && preparation.ProjectionId != Guid.Empty && expectedStatus)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta;
                if (retryAfter is null && response.Headers.RetryAfter?.Date is { } retryDate)
                    retryAfter = TimeSpan.FromSeconds(Math.Max(0, (retryDate - DateTimeOffset.UtcNow).TotalSeconds));
                return new(null, preparation, retryAfter);
            }
            if (response.StatusCode == HttpStatusCode.Accepted)
                throw new InvalidDataException("The calendar preparation response is invalid.");
        }
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<PageDto<ScheduleOccurrenceDto>>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The calendar page response is empty.");
        return new(TagDisplayHydration.Apply(result), null, null);
    }

    public async Task<ScheduleProjectionStatusDto> GetScheduleProjectionStatusAsync(Guid projectionId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<ScheduleProjectionStatusDto>($"api/v1/agenda/schedule/projections/{projectionId:D}", cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The calendar projection status response is empty.");
}
