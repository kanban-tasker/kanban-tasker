using System.Globalization;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AgendaGroupsViewDto> GetAgendaGroupsViewAsync(AgendaGroupsQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var result = await GetJsonAsync<AgendaGroupsViewDto>($"api/v1/agenda/my-plate/view{BuildAgendaGroupsQuery(query, page)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The grouped agenda view is empty.");

        foreach (var preview in result.Previews)
        {
            TagDisplayHydration.Apply(preview.Tasks);
        }

        return result;
    }

    public async Task<AgendaGroupsSummaryDto> GetAgendaGroupsSummaryAsync(AgendaGroupsQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<AgendaGroupsSummaryDto>($"api/v1/agenda/my-plate/summary{BuildAgendaGroupsQuery(query)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The grouped agenda summary is empty.");

    public async Task<PageDto<AgendaGroupDto>> GetAgendaGroupsPageAsync(AgendaGroupsQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<PageDto<AgendaGroupDto>>($"api/v1/agenda/my-plate/groups{BuildAgendaGroupsQuery(query, page)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The agenda groups response is empty.");

    public async Task<PageDto<AgendaTaskDto>> GetAgendaGroupTasksPageAsync(AgendaGroupsQuery query, string groupKey, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        TagDisplayHydration.Apply(await GetJsonAsync<PageDto<AgendaTaskDto>>($"api/v1/agenda/my-plate/group-tasks{BuildAgendaGroupsQuery(query, page, groupKey)}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The group tasks response is empty."));

    private static string BuildAgendaGroupsQuery(AgendaGroupsQuery query, PageRequest? page = null, string? groupKey = null) =>
        BuildQuery(new Dictionary<string, object?>
        {
            ["scope"] = query.Scope.ToString().ToLowerInvariant(), ["workspaceId"] = query.WorkspaceId,
            ["boardId"] = query.BoardId, ["query"] = query.Query, ["priority"] = query.Priority,
            ["includeArchived"] = query.IncludeArchived, ["grouping"] = query.Grouping, ["timeZoneId"] = query.TimeZoneId,
            ["asOf"] = query.AsOf?.ToString("O", CultureInfo.InvariantCulture), ["collectionVersion"] = query.CollectionVersion,
            ["pageSize"] = page?.PageSize, ["cursor"] = page?.Cursor, ["groupKey"] = groupKey,
            ["policy"] = query.Policy == KanbanTasker.Shared.Enums.AgendaGroupPolicy.Personal ? "Personal" : null,
            ["boardLabelStyle"] = query.Policy == KanbanTasker.Shared.Enums.AgendaGroupPolicy.Personal ? query.BoardLabelStyle.ToString() : null,
            ["anchorGroupKey"] = query.AnchorGroupKey, ["beforeGroupKey"] = query.BeforeGroupKey,
            ["anchorTaskId"] = query.AnchorTaskId, ["beforeTaskId"] = query.BeforeTaskId
        });
}
