using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    private Task<TodaySummaryDto> GetTodayHomeSummaryAsync(int accountId, AgendaQuery query, CancellationToken token,
        bool includeHomeBootstrap)
    {
        ValidateHomeTaskQuery(query);
        if (accountId <= 0 || query.AnchorTaskId is not null || query.BeforeTaskId is not null) throw InvalidHomeRequest();
        var context = NormalizeTodayHome(query.Scope, query.WorkspaceId, query.AsOf, query.TimeZoneId, query.CollectionVersion);
        return repository.ReadTodayHomeSummaryAsync(new(accountId, context.WorkspaceId, 1, context.Version, null),
            context.Window, token, includeHomeBootstrap && context.Version is null);
    }

    private async Task<PageDto<AgendaTaskDto>> GetTodayHomeTasksAsync(int accountId, string section, AgendaQuery query,
        PageRequest page, CancellationToken token)
    {
        ValidateHomeTaskQuery(query);
        ValidateAgendaSeek(query);
        if (query.AnchorTaskId is <= 0) throw InvalidHomeRequest();
        if (section is not ("today-due" or "today-attention" or "today-upcoming" or "today-high")) throw InvalidHomeRequest();
        var context = NormalizeTodayHome(query.Scope, query.WorkspaceId, query.AsOf, query.TimeZoneId, query.CollectionVersion);
        RequireHomePageVersion(context.Version, page);
        var result = await ReadAsync(accountId, context.WorkspaceId, "today-home-tasks",
            new { section, context, query.AnchorTaskId, query.BeforeTaskId, order = AgendaTaskOrder.DuePriority }, page,
            read => repository.ReadTodayHomeTasksAsync(read with { ExpectedVersion = context.Version }, section,
                context.Window, query.AnchorTaskId, query.BeforeTaskId, token));
        return result with { IsAnchoredWindow = query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue };
    }

    public async Task<PageDto<AgendaListItemDto>> GetTodayHomeListItemsAsync(int accountId, TodayHomeListQuery query,
        PageRequest page, CancellationToken token)
    {
        if (query.AnchorItemId is <= 0 || query.BeforeItemId is <= 0 ||
            query.AnchorItemId.HasValue && query.BeforeItemId.HasValue) throw InvalidHomeRequest();
        var context = NormalizeTodayHome(query.Scope, query.WorkspaceId, query.AsOf, query.TimeZoneId, query.CollectionVersion);
        RequireHomePageVersion(context.Version, page);
        var result = await ReadAsync(accountId, context.WorkspaceId, "today-home-list-items",
            new { context, query.AnchorItemId, query.BeforeItemId, order = "raw-due-id" }, page,
            read => repository.ReadTodayHomeListItemsAsync(read with { ExpectedVersion = context.Version }, context.Window,
                query.AnchorItemId, query.BeforeItemId, token));
        return result with { IsAnchoredWindow = query.AnchorItemId.HasValue || query.BeforeItemId.HasValue };
    }

    private static void ValidateHomeTaskQuery(AgendaQuery query)
    {
        if (UnsupportedHomeWindow(query) || UnsupportedHomeFilters(query)) throw InvalidHomeRequest();
    }

    private static bool UnsupportedHomeWindow(AgendaQuery query) => query.Date is not null || query.From is not null ||
        query.To is not null || query.BoardId is not null || query.IncludeArchived || query.DisplayMode != ScheduleDisplayMode.All ||
        query.Order is not (AgendaTaskOrder.Default or AgendaTaskOrder.DuePriority);

    private static bool UnsupportedHomeFilters(AgendaQuery query) => !string.IsNullOrEmpty(query.Query) ||
        !string.IsNullOrEmpty(query.Priority) || !string.IsNullOrEmpty(query.ColumnName) || !string.IsNullOrEmpty(query.Tag);

    private static void RequireHomePageVersion(string? version, PageRequest page)
    {
        if (string.IsNullOrWhiteSpace(version) || page.PageSize is < 1 or > 50) throw InvalidHomeRequest();
    }

    private static HomeContext NormalizeTodayHome(AgendaScope scope, int? workspaceId, DateTimeOffset? asOf,
        string? timeZoneId, string? version)
    {
        if (!Enum.IsDefined(scope) || scope == AgendaScope.Current && workspaceId is not > 0 ||
            asOf is not { Year: >= 2 and <= 9997 } || InvalidHomeVersion(version)) throw InvalidHomeRequest();
        var normalizedZone = NormalizeTimeZone(timeZoneId, required: true)!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(normalizedZone);
        var instant = asOf.Value.ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        var window = new TodayHomeWindow(local, ResolveHomeLocal(local.Date, zone),
            ResolveHomeLocal(local.Date.AddDays(1), zone), ResolveHomeLocal(local.DateTime.AddDays(7), zone));
        return new(scope == AgendaScope.Current ? workspaceId!.Value : 0, normalizedZone, window, version);
    }

    private static DateTimeOffset ResolveHomeLocal(DateTime value, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // Calendar-day addition preserves smaller wall-clock components across a forward gap.
            var gap = zone.GetUtcOffset(local.AddDays(1)) - zone.GetUtcOffset(local.AddDays(-1));
            if (gap <= TimeSpan.Zero) throw InvalidHomeRequest();
            local = local.Add(gap);
            if (zone.IsInvalidTime(local)) throw InvalidHomeRequest();
        }
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static CollectionPageException InvalidHomeRequest() => new("paging_request_invalid", "A stable Home instant, timezone and coherent bounded query are required.");
    private static bool InvalidHomeVersion(string? version) => version is not null &&
        (string.IsNullOrWhiteSpace(version) || version.Length > 128);
    private sealed record HomeContext(int WorkspaceId, string TimeZoneId, TodayHomeWindow Window, string? Version);
}
