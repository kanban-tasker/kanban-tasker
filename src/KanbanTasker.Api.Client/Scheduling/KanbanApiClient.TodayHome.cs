using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<PageDto<AgendaListItemDto>> GetTodayHomeListItemsPageAsync(TodayHomeListQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var parameters = BuildQuery(new Dictionary<string, object?>
        {
            ["scope"] = query.Scope.ToString().ToLowerInvariant(), ["workspaceId"] = query.WorkspaceId,
            ["asOf"] = query.AsOf?.ToString("O"), ["timeZoneId"] = query.TimeZoneId,
            ["collectionVersion"] = query.CollectionVersion, ["anchorItemId"] = query.AnchorItemId,
            ["beforeItemId"] = query.BeforeItemId, ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor
        });
        return TagDisplayHydration.Apply(await GetJsonAsync<PageDto<AgendaListItemDto>>($"api/v1/agenda/today/list-items{parameters}", cancellationToken,
            accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The Home list-item page response is empty."));
    }
}
