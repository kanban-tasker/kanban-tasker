using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<PageDto<ScheduleOccurrenceDto>> GetScheduleDayPageAsync(Guid projectionId, ScheduleDaysQuery query,
        DateOnly date, PageRequest page, CancellationToken cancellationToken = default, string? accountAccessToken = null,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        if (projectionId == Guid.Empty) throw new ArgumentException("The calendar scope is invalid.");
        var suffix = BuildQuery(new Dictionary<string, object?>
        {
            ["fromDate"] = query.FromDate?.ToString("yyyy-MM-dd"), ["toDate"] = query.ToDate?.ToString("yyyy-MM-dd"),
            ["timeZoneId"] = query.TimeZoneId, ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor,
            ["anchorOccurrenceOrdinal"] = occurrenceSeek?.AnchorOccurrenceOrdinal,
            ["beforeOccurrenceOrdinal"] = occurrenceSeek?.BeforeOccurrenceOrdinal,
            ["collectionVersion"] = occurrenceSeek?.CollectionVersion
        });
        var result = await GetJsonAsync<PageDto<ScheduleOccurrenceDto>>($"api/v1/agenda/schedule/projections/{projectionId:D}/days/{date:yyyy-MM-dd}/occurrences{suffix}",
            cancellationToken, accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The calendar day page is empty.");
        return TagDisplayHydration.Apply(result);
    }

    public async Task<ScheduleDaysSummaryDto> GetScheduleDaysAsync(Guid projectionId, ScheduleDaysQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (projectionId == Guid.Empty) throw new ArgumentException("The calendar scope is invalid.");
        var suffix = BuildQuery(new Dictionary<string, object?>
        {
            ["fromDate"] = query.FromDate?.ToString("yyyy-MM-dd"), ["toDate"] = query.ToDate?.ToString("yyyy-MM-dd"),
            ["timeZoneId"] = query.TimeZoneId
        });
        return await GetJsonAsync<ScheduleDaysSummaryDto>($"api/v1/agenda/schedule/projections/{projectionId:D}/days{suffix}",
            cancellationToken, accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The calendar day response is empty.");
    }
}
