using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<PageDto<AgendaBoardSummaryDto>> GetAgendaBoardChoicesPageAsync(AgendaBoardsQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<PageDto<AgendaBoardSummaryDto>>("api/v1/agenda/boards" + BuildQuery(new Dictionary<string, object?>
        {
            ["scope"] = query.Scope.ToString().ToLowerInvariant(), ["workspaceId"] = query.WorkspaceId, ["query"] = query.Query,
            ["policy"] = query.Policy.ToString(), ["boardLabelStyle"] = query.BoardLabelStyle.ToString(),
            ["collectionVersion"] = query.CollectionVersion, ["anchorBoardId"] = query.AnchorBoardId, ["beforeBoardId"] = query.BeforeBoardId,
            ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor
        }), cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The agenda boards response is empty.");

    public async Task<PageDto<AgendaBoardSummaryDto>> GetAgendaBoardsPageAsync(AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var paging = BuildQuery(new Dictionary<string, object?> { ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor });
        return await GetJsonAsync<PageDto<AgendaBoardSummaryDto>>(
            $"api/v1/agenda/boards{BuildAgendaQuery(query)}&{paging.TrimStart('?')}", cancellationToken,
            accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The agenda boards response is empty.");
    }
}
