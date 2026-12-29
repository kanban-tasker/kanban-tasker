using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public Task<TodaySummaryDto> GetTodaySummaryAsync(int accountId, AgendaQuery query, CancellationToken cancellationToken,
        bool includeHomeBootstrap = false, bool includeTaskBootstrap = false)
    {
        if (query.Profile != AgendaTaskProfile.Default) throw InvalidScheduledWidgetRequest();
        if (query.TodayMode == AgendaTodayMode.Home)
            return GetTodayHomeSummaryAsync(accountId, query, cancellationToken, includeHomeBootstrap);
        if (!Enum.IsDefined(query.TodayMode)) throw InvalidHomeRequest();
        if (accountId <= 0 || !Enum.IsDefined(query.Scope) ||
            (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0) ||
            query.Date is not { } date || date.Year is < 2 or > 9998)
            throw new CollectionPageException("paging_request_invalid", "An authorized scope and stable client-local date are required.");

        var start = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, date.Offset);
        return repository.ReadTodaySummaryAsync(accountId, query.Scope == AgendaScope.Current ? query.WorkspaceId!.Value : 0,
            start, cancellationToken, includeTaskBootstrap && CanBundleTodayTasks(query));
    }

    // This snapshot cannot satisfy seeks, filtered pages, alternate orderings or a pinned revision.
    private static bool CanBundleTodayTasks(AgendaQuery query)
    {
        return query.Order == default && query.AnchorTaskId is null && query.BeforeTaskId is null &&
            query.CollectionVersion is null && query.BoardId is null && !query.ExcludeCompleted &&
            string.IsNullOrEmpty(query.Query) && string.IsNullOrEmpty(query.Priority) &&
            string.IsNullOrEmpty(query.ColumnName) && string.IsNullOrEmpty(query.Tag);
    }

    public async Task<PageDto<AgendaTaskDto>> GetAgendaTasksAsync(int accountId, string section, AgendaQuery query,
        PageRequest page, CancellationToken cancellationToken)
    {
        if (query.Profile == AgendaTaskProfile.ScheduledWidget)
            return await GetScheduledWidgetTasksAsync(accountId, section, query, page, cancellationToken);
        if (!Enum.IsDefined(query.Profile)) throw InvalidScheduledWidgetRequest();
        if (query.TodayMode == AgendaTodayMode.Home)
            return await GetTodayHomeTasksAsync(accountId, section, query, page, cancellationToken);
        if (!Enum.IsDefined(query.TodayMode)) throw InvalidHomeRequest();
        if (section is not ("today-due" or "today-overdue" or "my-plate" or "calendar") ||
            !Enum.IsDefined(query.Order) || (query.Order == AgendaTaskOrder.Widget && section is not ("today-due" or "today-overdue")) ||
            !Enum.IsDefined(query.Scope) || (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0) ||
            query.BoardId is <= 0 || query.AnchorTaskId is <= 0 || (query.Query?.Length ?? 0) > 500 || (query.Priority?.Length ?? 0) > 100 ||
            (query.ColumnName?.Length ?? 0) > 200 || (query.Tag?.Length ?? 0) > 200)
            throw new CollectionPageException("paging_request_invalid", "The agenda request is invalid.");
        ValidateAgendaSeek(query);

        var normalized = new AgendaQuery
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            BoardId = query.BoardId, IncludeArchived = section == "my-plate" && query.IncludeArchived,
            Query = query.Query?.Trim() ?? string.Empty, Priority = query.Priority?.Trim() ?? string.Empty,
            ColumnName = query.ColumnName?.Trim() ?? string.Empty, Tag = query.Tag?.Trim() ?? string.Empty,
            ExcludeCompleted = query.ExcludeCompleted, AnchorTaskId = query.AnchorTaskId,
            BeforeTaskId = query.BeforeTaskId, Order = query.Order
        };
        if (section.StartsWith("today-", StringComparison.Ordinal))
        {
            if (query.Date is not { } date || date.Year is < 2 or > 9998)
                throw new CollectionPageException("paging_request_invalid", "A stable client-local date is required.");
            var start = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, date.Offset);
            normalized.From = start;
            normalized.To = start.AddDays(1).ToUniversalTime();
        }
        if (section == "calendar")
        {
            if (query.From is not { } from || query.To is not { } to || to <= from || to - from > TimeSpan.FromDays(366))
                throw new CollectionPageException("paging_request_invalid", "A calendar window of at most 366 days is required.");
            normalized.From = from.ToUniversalTime();
            normalized.To = to.ToUniversalTime();
        }
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "agenda-tasks", new { section, query = normalized }, page,
            read => repository.ReadAgendaTasksAsync(read, section, normalized, cancellationToken));
        return result with { IsAnchoredWindow = normalized.AnchorTaskId is not null || normalized.BeforeTaskId is not null };
    }

    private static void ValidateAgendaSeek(AgendaQuery query)
    {
        if (query.BeforeTaskId is <= 0 || query.BeforeTaskId.HasValue && query.AnchorTaskId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Specify one positive agenda task anchor.");
    }
}
