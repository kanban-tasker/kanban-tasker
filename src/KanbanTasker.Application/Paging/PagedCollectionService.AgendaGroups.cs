using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<AgendaGroupsViewDto> GetAgendaGroupsViewAsync(int accountId, AgendaGroupsQuery query,
        PageRequest page, CancellationToken cancellationToken)
    {
        if (page.PageSize > 8)
            throw new CollectionPageException("paging_request_invalid", "At most eight group previews may be requested.");
        var normalized = NormalizeAgendaGroups(query);
        var summary = await GetAgendaGroupsSummaryAsync(accountId, normalized, cancellationToken);
        normalized.CollectionVersion = summary.CollectionVersion;
        var groups = await GetAgendaGroupsAsync(accountId, normalized, page, cancellationToken);
        var previews = new List<AgendaGroupPreviewDto>(groups.Items.Count);
        foreach (var group in groups.Items)
        {
            var tasks = await GetAgendaGroupTasksAsync(accountId, normalized, group.Key, new PageRequest { PageSize = 8 }, cancellationToken);
            previews.Add(new(group.Key, tasks));
        }
        return new(summary, groups, previews);
    }

    public Task<AgendaGroupsSummaryDto> GetAgendaGroupsSummaryAsync(int accountId, AgendaGroupsQuery query,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeAgendaGroups(query);
        if (accountId <= 0) throw new CollectionPageException("paging_request_invalid", "The account is invalid.");
        if (normalized.Policy == AgendaGroupPolicy.Personal)
        {
            ValidatePersonalAnchors(normalized, "summary");
            return repository.ReadPersonalSummaryAsync(new(accountId, normalized.WorkspaceId ?? 0, 1, normalized.CollectionVersion, null),
                normalized, PersonalWindow(normalized), cancellationToken);
        }
        ValidateStandardAgendaAnchors(normalized, "summary");
        return repository.ReadAgendaGroupsSummaryAsync(accountId, normalized.WorkspaceId ?? 0, normalized, cancellationToken);
    }

    public async Task<PageDto<AgendaGroupDto>> GetAgendaGroupsAsync(int accountId, AgendaGroupsQuery query,
        PageRequest page, CancellationToken cancellationToken)
    {
        var normalized = NormalizeAgendaGroups(query);
        if (normalized.Policy == AgendaGroupPolicy.Personal)
            return await GetPersonalGroupsAsync(accountId, normalized, page, cancellationToken);
        ValidateStandardAgendaAnchors(normalized, "groups");
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "agenda-groups", normalized, page,
            read => repository.ReadAgendaGroupsAsync(WithGroupVersion(read, normalized), normalized, cancellationToken));
        return result with { IsAnchoredWindow = normalized.AnchorGroupKey is not null || normalized.BeforeGroupKey is not null };
    }

    public async Task<PageDto<AgendaTaskDto>> GetAgendaGroupTasksAsync(int accountId, AgendaGroupsQuery query,
        string groupKey, PageRequest page, CancellationToken cancellationToken)
    {
        var normalized = NormalizeAgendaGroups(query);
        if (string.IsNullOrEmpty(groupKey) || groupKey.Length > 512)
            throw new CollectionPageException("paging_request_invalid", "The group is invalid.");
        if (normalized.Policy == AgendaGroupPolicy.Personal)
            return await GetPersonalGroupTasksAsync(accountId, normalized, groupKey, page, cancellationToken);
        ValidateStandardAgendaAnchors(normalized, "tasks");
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "agenda-group-tasks", new { query = normalized, groupKey }, page,
            read => repository.ReadAgendaGroupTasksAsync(WithGroupVersion(read, normalized), normalized, groupKey, cancellationToken));
        return result with { IsAnchoredWindow = normalized.AnchorTaskId.HasValue || normalized.BeforeTaskId.HasValue };
    }

    private static CollectionPageRead WithGroupVersion(CollectionPageRead read, AgendaGroupsQuery query) =>
        read with { ExpectedVersion = query.CollectionVersion ?? read.ExpectedVersion };

    private static AgendaGroupsQuery NormalizeAgendaGroups(AgendaGroupsQuery query)
    {
        if (query.Policy == AgendaGroupPolicy.Personal) return NormalizePersonalGroups(query);
        if (!Enum.IsDefined(query.Policy))
            throw new CollectionPageException("paging_request_invalid", "The grouped agenda policy is invalid.");
        if (!Enum.IsDefined(query.Scope) || (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0) ||
            query.BoardId is <= 0 || (query.Query?.Length ?? 0) > 500 || (query.Priority?.Length ?? 0) > 20 ||
            query.Grouping is not ("due" or "board" or "priority" or "column") ||
            query.AsOf is not { Year: >= 2 and <= 9997 } || query.CollectionVersion?.Length > 256)
            throw new CollectionPageException("paging_request_invalid", "The grouped agenda request is invalid.");

        var priority = query.Priority?.Trim().ToUpperInvariant() ?? string.Empty;
        if (priority is not ("" or "ALL" or "CRITICAL" or "HIGH" or "MEDIUM" or "LOW" or "NONE"))
            throw new CollectionPageException("paging_request_invalid", "The priority filter is invalid.");

        return new AgendaGroupsQuery
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            BoardId = query.BoardId, Query = query.Query?.Trim() ?? string.Empty, Priority = priority,
            IncludeArchived = query.IncludeArchived, Grouping = query.Grouping,
            TimeZoneId = NormalizeTimeZone(query.TimeZoneId, required: true)!, AsOf = query.AsOf!.Value.ToUniversalTime(),
            CollectionVersion = query.CollectionVersion,
            AnchorGroupKey = query.AnchorGroupKey, BeforeGroupKey = query.BeforeGroupKey,
            AnchorTaskId = query.AnchorTaskId, BeforeTaskId = query.BeforeTaskId
        };
    }

    private static void ValidateStandardAgendaAnchors(AgendaGroupsQuery query, string resource)
    {
        var hasGroupAnchor = query.AnchorGroupKey is not null || query.BeforeGroupKey is not null;
        var hasTaskAnchor = query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue;
        if (InvalidStandardGroupAnchor(query) || InvalidStandardTaskAnchor(query))
            throw new CollectionPageException("paging_request_invalid", "The grouped agenda anchor is invalid.");
        if (hasGroupAnchor && resource != "groups" || hasTaskAnchor && resource != "tasks" ||
            (hasGroupAnchor || hasTaskAnchor) && string.IsNullOrWhiteSpace(query.CollectionVersion))
            throw new CollectionPageException("paging_request_invalid", "A matching collection version and resource are required for an agenda anchor.");
    }

    private static bool InvalidStandardGroupAnchor(AgendaGroupsQuery query) =>
        query.AnchorGroupKey?.Length is 0 or > 512 || query.BeforeGroupKey?.Length is 0 or > 512 ||
        query.AnchorGroupKey is not null && query.BeforeGroupKey is not null;

    private static bool InvalidStandardTaskAnchor(AgendaGroupsQuery query) =>
        query.AnchorTaskId is <= 0 || query.BeforeTaskId is <= 0 ||
        query.AnchorTaskId.HasValue && query.BeforeTaskId.HasValue;
}
