using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<ListTagGroupSummaryDto>> GetListItemTagGroupsPageAsync(
        int workspaceId,
        int listId,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        string? beforeGroupHandle = null,
        string? anchorGroupHandle = null)
    {
        var query = ListItemPageFilters(filters);
        query["beforeGroupHandle"] = beforeGroupHandle;
        query["anchorGroupHandle"] = anchorGroupHandle;

        return GetPageAsync<ListTagGroupSummaryDto>($"api/v1/workspaces/{workspaceId}/lists/{listId}/item-tag-groups",
            page, query, cancellationToken, accountAccessToken);
    }

    public Task<PageDto<TaskListItemDto>> GetListItemTagGroupItemsPageAsync(
        int workspaceId,
        int listId,
        string groupHandle,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        int? anchorItemId = null,
        int? beforeItemId = null)
    {
        var query = ListItemPageFilters(filters);
        query["groupHandle"] = groupHandle;
        query["anchorItemId"] = anchorItemId;
        query["beforeItemId"] = beforeItemId;

        return GetPageAsync<TaskListItemDto>(
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/item-tag-groups/items",
            page, query, cancellationToken, accountAccessToken);
    }
}
