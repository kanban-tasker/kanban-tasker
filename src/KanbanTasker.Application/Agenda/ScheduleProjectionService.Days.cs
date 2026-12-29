using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KanbanTasker.Application.Agenda;

public sealed partial class ScheduleProjectionService
{
    public Task<ScheduleDaysSummaryDto> DaysAsync(int accountId, Guid projectionId, ScheduleDaysQuery query,
        CancellationToken cancellationToken)
    {
        RequireDayScope(accountId, projectionId);
        return repository.ReadDaysAsync(accountId, projectionId, DayWindows(query), cancellationToken);
    }

    public async Task<PageDto<ScheduleOccurrenceDto>> DayPageAsync(int accountId, Guid projectionId, ScheduleDaysQuery query,
        DateOnly date, PageRequest page, CancellationToken cancellationToken, ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        RequireDayScope(accountId, projectionId);
        var seek = NormalizeOccurrenceSeek(occurrenceSeek, projectionId);
        var days = DayWindows(query);
        if (date < query.FromDate || date >= query.ToDate || page.PageSize is < 1 or > 100 || page.Cursor?.Length > 4096)
            throw Invalid("The calendar day page request is invalid.");
        var binding = OccurrenceSeekBinding(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { accountId, projectionId, date, query.FromDate, query.ToDate, query.TimeZoneId, page.PageSize, collection = "schedule-days", version = 1 })))), seek);
        PagePosition? after = null;
        if (!string.IsNullOrEmpty(page.Cursor))
        {
            var cursor = cursors.Unprotect(page.Cursor);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cursor.Binding), Encoding.UTF8.GetBytes(binding)) ||
                cursor.Version != projectionId.ToString("N"))
                throw new CollectionPageException("paging_cursor_invalid", "The calendar cursor does not match this day.");
            after = cursor.Position;
        }
        var result = await repository.ReadDayPageAsync(accountId, projectionId, days, date, page.PageSize, after, cancellationToken, seek);
        var next = result.Next is null ? null : cursors.Protect(new(binding, projectionId.ToString("N"), result.Next));
        return new(result.Items, next, result.Version, result.TotalCount,
            IsAnchoredWindow: seek.AnchorOccurrenceOrdinal.HasValue || seek.BeforeOccurrenceOrdinal.HasValue, ProjectionId: projectionId)
        {
            TagDisplay = result.TagDisplay
        };
    }

    private static void RequireDayScope(int accountId, Guid projectionId)
    {
        if (accountId <= 0 || projectionId == Guid.Empty) throw Invalid("The calendar scope is invalid.");
    }

    private static IReadOnlyList<ScheduleDayWindow> DayWindows(ScheduleDaysQuery query)
    {
        if (query.FromDate is not { Year: >= 2 and <= 9997 } ||
            query.ToDate is not { Year: >= 2 and <= 9997 } || query.ToDate <= query.FromDate ||
            query.ToDate.Value.DayNumber - query.FromDate.Value.DayNumber > 366 ||
            string.IsNullOrWhiteSpace(query.TimeZoneId) || query.TimeZoneId.Length > 128)
            throw Invalid("Provide the complete calendar date window and display time zone.");
        var zone = ScheduleTimeZone.Resolve(query.TimeZoneId)!;
        var days = new List<ScheduleDayWindow>();
        for (var date = query.FromDate.Value; date < query.ToDate; date = date.AddDays(1))
            days.Add(new(date, StartOfDayTicks(date, zone), StartOfDayTicks(date.AddDays(1), zone)) { TimeZoneId = zone.Id });
        return days;
    }

    private static long StartOfDayTicks(DateOnly date, TimeZoneInfo zone)
    {
        return ScheduleTimeZone.AtLocal(date.ToDateTime(TimeOnly.MinValue), zone).UtcTicks;
    }
}
