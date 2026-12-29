using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    private async Task<PageDto<AgendaGroupDto>> GetPersonalGroupsAsync(int accountId, AgendaGroupsQuery query,
        PageRequest page, CancellationToken token)
    {
        ValidatePersonalAnchors(query, "groups");
        RequirePersonalPage(query.CollectionVersion, page);
        var result = await ReadAsync(accountId, query.WorkspaceId ?? 0, "personal-groups", query, page,
            read => repository.ReadPersonalGroupsAsync(WithGroupVersion(read, query), query, PersonalWindow(query), token));
        return result with { IsAnchoredWindow = query.AnchorGroupKey is not null || query.BeforeGroupKey is not null };
    }

    private async Task<PageDto<AgendaTaskDto>> GetPersonalGroupTasksAsync(int accountId, AgendaGroupsQuery query,
        string groupKey, PageRequest page, CancellationToken token)
    {
        ValidatePersonalAnchors(query, "tasks");
        RequirePersonalPage(query.CollectionVersion, page);
        var result = await ReadAsync(accountId, query.WorkspaceId ?? 0, "personal-group-tasks", new { query, groupKey }, page,
            read => repository.ReadPersonalGroupTasksAsync(WithGroupVersion(read, query), query, PersonalWindow(query), groupKey, token));
        return result with { IsAnchoredWindow = query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue };
    }

    private static AgendaGroupsQuery NormalizePersonalGroups(AgendaGroupsQuery query)
    {
        if (!Enum.IsDefined(query.Scope) || !Enum.IsDefined(query.BoardLabelStyle) ||
            query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0 || query.BoardId is <= 0 ||
            (query.Query?.Length ?? 0) > 500 || query.Grouping is not ("due" or "priority" or "board" or "column") ||
            query.AsOf is not { Year: >= 2 and <= 9997 } || InvalidHomeVersion(query.CollectionVersion) ||
            query.Priority is not (null or "" or "All" or "None" or "Low" or "Medium" or "High")) throw InvalidPersonalRequest();
        return new()
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            BoardId = query.BoardId, Query = query.Query?.Trim() ?? string.Empty, Priority = query.Priority ?? string.Empty,
            IncludeArchived = query.IncludeArchived, Grouping = query.Grouping, AsOf = query.AsOf.Value.ToUniversalTime(),
            TimeZoneId = NormalizeTimeZone(query.TimeZoneId, required: true)!, CollectionVersion = query.CollectionVersion,
            Policy = query.Policy, BoardLabelStyle = query.BoardLabelStyle,
            AnchorGroupKey = query.AnchorGroupKey, BeforeGroupKey = query.BeforeGroupKey,
            AnchorTaskId = query.AnchorTaskId, BeforeTaskId = query.BeforeTaskId
        };
    }

    private static PersonalTaskViewWindow PersonalWindow(AgendaGroupsQuery query)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(query.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(query.AsOf!.Value, zone);
        var today = local.Date;
        var lastSecond = today.AddHours(23).AddMinutes(59).AddSeconds(59);
        return new(local, ResolveHomeLocal(today, zone), ResolveHomeLocal(today.AddDays(1), zone),
            ResolveHomeLocal(lastSecond, zone), ResolveHomeLocal(lastSecond.AddDays(7), zone));
    }

    private static void RequirePersonalPage(string? version, PageRequest page)
    {
        if (string.IsNullOrWhiteSpace(version) || page.PageSize is < 1 or > 50) throw InvalidPersonalRequest();
    }

    private static void ValidatePersonalAnchors(AgendaGroupsQuery query, string resource)
    {
        if (query.AnchorTaskId is <= 0 || query.BeforeTaskId is <= 0 ||
            query.AnchorTaskId.HasValue && query.BeforeTaskId.HasValue ||
            query.AnchorGroupKey is not null && query.BeforeGroupKey is not null ||
            query.AnchorGroupKey?.Length is 0 or > 32 || query.BeforeGroupKey?.Length is 0 or > 32) throw InvalidPersonalRequest();
        if (resource != "tasks" && (query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue) ||
            resource != "groups" && (query.AnchorGroupKey is not null || query.BeforeGroupKey is not null)) throw InvalidPersonalRequest();
    }

    public Task<PageDto<AgendaBoardSummaryDto>> GetAgendaBoardChoicesAsync(int accountId, AgendaBoardsQuery query,
        PageRequest page, CancellationToken token)
    {
        if (query.Policy == AgendaGroupPolicy.Standard)
            return GetStandardAgendaBoardChoicesAsync(accountId, query, page, token);
        if (query.Policy != AgendaGroupPolicy.Personal || !Enum.IsDefined(query.Scope) || !Enum.IsDefined(query.BoardLabelStyle) ||
            query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0 || (query.Query?.Length ?? 0) > 500 ||
            query.AnchorBoardId is <= 0 || query.BeforeBoardId is <= 0 || query.AnchorBoardId.HasValue && query.BeforeBoardId.HasValue ||
            InvalidHomeVersion(query.CollectionVersion)) throw InvalidPersonalRequest();
        RequirePersonalPage(query.CollectionVersion, page);
        var normalized = new AgendaBoardsQuery
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            Query = query.Query?.Trim() ?? string.Empty, Policy = query.Policy, BoardLabelStyle = query.BoardLabelStyle,
            CollectionVersion = query.CollectionVersion, AnchorBoardId = query.AnchorBoardId, BeforeBoardId = query.BeforeBoardId
        };
        return ReadPersonalBoardsAsync(accountId, normalized, page, token);
    }

    private async Task<PageDto<AgendaBoardSummaryDto>> ReadPersonalBoardsAsync(int accountId, AgendaBoardsQuery query,
        PageRequest page, CancellationToken token)
    {
        var result = await ReadAsync(accountId, query.WorkspaceId ?? 0, "personal-boards", query, page,
            read => repository.ReadPersonalBoardsAsync(read with { ExpectedVersion = query.CollectionVersion }, query, token));
        return result with { IsAnchoredWindow = query.AnchorBoardId.HasValue || query.BeforeBoardId.HasValue };
    }

    private static CollectionPageException InvalidPersonalRequest() => new("paging_request_invalid", "A stable Personal policy, instant, timezone and coherent bounded query are required.");
}
