using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    private async Task<PageDto<AgendaTaskDto>> GetScheduledWidgetTasksAsync(int accountId, string section,
        AgendaQuery query, PageRequest page, CancellationToken token)
    {
        ValidateScheduledWidgetQuery(section, query);
        ValidateAgendaSeek(query);
        var normalized = NormalizeScheduledWidget(query);
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "agenda-scheduled-widget",
            normalized, page, read => repository.ReadAgendaTasksAsync(
                read with { ExpectedVersion = read.ExpectedVersion ?? normalized.CollectionVersion }, section, normalized, token));
        return result with { IsAnchoredWindow = query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue };
    }

    private static void ValidateScheduledWidgetQuery(string section, AgendaQuery query)
    {
        if (section != "my-plate" || query.TodayMode != AgendaTodayMode.Legacy ||
            query.Order != AgendaTaskOrder.Default || query.DisplayMode != ScheduleDisplayMode.All ||
            InvalidScheduledWidgetOwner(query) || UnsupportedScheduledWidgetWindow(query) ||
            UnsupportedScheduledWidgetFilters(query))
            throw InvalidScheduledWidgetRequest();
    }

    private static bool InvalidScheduledWidgetOwner(AgendaQuery query) =>
        !Enum.IsDefined(query.Scope) || query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0 ||
        query.AsOf is not { Year: >= 2 and <= 9997 } || InvalidHomeVersion(query.CollectionVersion) ||
        query.AnchorTaskId is <= 0;

    private static bool UnsupportedScheduledWidgetWindow(AgendaQuery query) =>
        query.Date is not null || query.From is not null || query.To is not null || query.BoardId is not null;

    private static bool UnsupportedScheduledWidgetFilters(AgendaQuery query) =>
        query.IncludeArchived || query.ExcludeCompleted || !string.IsNullOrEmpty(query.Query) ||
        !string.IsNullOrEmpty(query.Priority) || !string.IsNullOrEmpty(query.ColumnName) || !string.IsNullOrEmpty(query.Tag);

    private static AgendaQuery NormalizeScheduledWidget(AgendaQuery query)
    {
        var zoneId = NormalizeTimeZone(query.TimeZoneId, required: true)!;
        var instant = query.AsOf!.Value.ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        // Preserve the original Today route's offset at the request instant, including transition days.
        var dayStart = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
        return new()
        {
            Profile = AgendaTaskProfile.ScheduledWidget,
            Scope = query.Scope,
            WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            AsOf = instant,
            TimeZoneId = zoneId,
            From = dayStart,
            To = dayStart.AddDays(1).ToUniversalTime(),
            CollectionVersion = query.CollectionVersion,
            AnchorTaskId = query.AnchorTaskId,
            BeforeTaskId = query.BeforeTaskId
        };
    }

    private static CollectionPageException InvalidScheduledWidgetRequest() =>
        new("paging_request_invalid", "A stable scheduled-widget scope, instant, timezone and bounded task query are required.");
}
