using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<BoardColumnSummaryDto>> GetEffectiveBoardColumnsPageAsync(int workspaceId,
        int boardId, TaskSearchOptions filters, PageRequest page, CancellationToken cancellationToken = default,
        string? accountAccessToken = null, int? anchorColumnId = null, int? beforeColumnId = null) =>
        GetPageAsync<BoardColumnSummaryDto>($"api/v1/workspaces/{workspaceId}/boards/{boardId}/effective-columns", page,
            new()
            {
                ["query"] = filters.Query, ["archive"] = filters.Archive, ["sort"] = filters.Sort,
                ["timeZoneId"] = filters.TimeZoneId, ["anchorColumnId"] = anchorColumnId,
                ["beforeColumnId"] = beforeColumnId
            }, cancellationToken, accountAccessToken);
}
