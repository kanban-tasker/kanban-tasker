using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<BoardColumnSummaryDto>> GetBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions filters, PageRequest page, CancellationToken cancellationToken = default, string? accountAccessToken = null,
        BoardColumnPageAnchor? anchor = null) =>
        GetPageAsync<BoardColumnSummaryDto>($"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns", page,
            new() { ["query"] = filters.Query, ["archive"] = filters.Archive,
                ["includeArchived"] = filters.IncludeArchived, ["priority"] = filters.Priority,
                ["from"] = filters.From?.ToString("O"), ["to"] = filters.To?.ToString("O"),
                ["anchorColumnId"] = anchor?.AnchorColumnId, ["anchorGroupKey"] = anchor?.AnchorGroupKey }, cancellationToken, accountAccessToken);
}
