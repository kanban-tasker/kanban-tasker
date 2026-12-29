using System.Globalization;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<CalendarDaysSummaryDto> GetCalendarDaysAsync(CalendarDaysQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<CalendarDaysSummaryDto>($"api/v1/agenda/calendar/days{BuildCalendarDaysQuery(query)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The calendar day summary is empty.");

    public async Task<PageDto<AgendaTaskDto>> GetCalendarDayTasksPageAsync(CalendarDaysQuery query, DateOnly date, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        TagDisplayHydration.Apply(await GetJsonAsync<PageDto<AgendaTaskDto>>($"api/v1/agenda/calendar/days/{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}/tasks{BuildCalendarDaysQuery(query, page)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The calendar day page is empty."));

    private static string BuildCalendarDaysQuery(CalendarDaysQuery query, PageRequest? page = null) =>
        BuildQuery(new Dictionary<string, object?>
        {
            ["scope"] = query.Scope.ToString().ToLowerInvariant(), ["workspaceId"] = query.WorkspaceId,
            ["fromDate"] = query.FromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["toDate"] = query.ToDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["timeZoneId"] = query.TimeZoneId, ["collectionVersion"] = query.CollectionVersion,
            ["pageSize"] = page?.PageSize, ["cursor"] = page?.Cursor, ["anchorTaskId"] = query.AnchorTaskId,
            ["sort"] = query.Sort, ["beforeTaskId"] = query.BeforeTaskId,
            ["dayBasis"] = query.DayBasis.ToString()
        });
}
