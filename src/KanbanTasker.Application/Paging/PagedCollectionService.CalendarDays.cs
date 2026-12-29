using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public Task<CalendarDaysSummaryDto> GetCalendarDaysAsync(int accountId, CalendarDaysQuery query, CancellationToken cancellationToken)
    {
        if (accountId <= 0) throw new CollectionPageException("paging_request_invalid", "The account is invalid.");
        if (query.AnchorTaskId is not null || query.BeforeTaskId is not null)
            throw new CollectionPageException("paging_request_invalid", "A scroll anchor applies only to a day-task page.");
        return repository.ReadCalendarDaysAsync(accountId, NormalizeCalendarDays(query), cancellationToken);
    }

    public async Task<PageDto<AgendaTaskDto>> GetCalendarDayTasksAsync(int accountId, CalendarDaysQuery query,
        DateOnly date, PageRequest page, CancellationToken cancellationToken)
    {
        var normalized = NormalizeCalendarDays(query);
        if (date < normalized.FromDate || date >= normalized.ToDate)
            throw new CollectionPageException("paging_request_invalid", "The selected date is outside the calendar window.");
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "calendar-day-tasks", new { query = normalized, date }, page,
            read => repository.ReadCalendarDayTasksAsync(read with { ExpectedVersion = normalized.CollectionVersion ?? read.ExpectedVersion },
                normalized, date, cancellationToken));
        return result with { IsAnchoredWindow = normalized.AnchorTaskId is not null || normalized.BeforeTaskId is not null };
    }

    private static CalendarDaysQuery NormalizeCalendarDays(CalendarDaysQuery query)
    {
        var sort = query.Sort?.Trim().ToLowerInvariant() ?? "raw-due";
        if (!Enum.IsDefined(query.Scope) || !Enum.IsDefined(query.DayBasis) || (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0) ||
            query.FromDate is not { Year: >= 2 and <= 9997 } || query.ToDate is not { Year: >= 2 and <= 9997 } ||
            query.ToDate <= query.FromDate || query.ToDate.Value.DayNumber - query.FromDate.Value.DayNumber > 366 ||
            query.CollectionVersion?.Length > 256 || sort is not ("raw-due" or "effective-due" or "raw-due-priority"))
            throw new CollectionPageException("paging_request_invalid", "A valid calendar window of at most 366 days is required.");
        ValidateCalendarSeek(query);
        return new CalendarDaysQuery
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            FromDate = query.FromDate, ToDate = query.ToDate, TimeZoneId = NormalizeTimeZone(query.TimeZoneId, required: true)!, DayBasis = query.DayBasis,
            CollectionVersion = query.CollectionVersion, AnchorTaskId = query.AnchorTaskId, BeforeTaskId = query.BeforeTaskId, Sort = sort
        };
    }

    private static void ValidateCalendarSeek(CalendarDaysQuery query)
    {
        if (query.AnchorTaskId is <= 0 || query.BeforeTaskId is <= 0 ||
            query.AnchorTaskId.HasValue && query.BeforeTaskId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Specify one positive calendar task anchor.");
    }
}
