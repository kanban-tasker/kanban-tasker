using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/item-tag-groups")]
    public Task<IActionResult> ListItemTagGroups(
        int workspaceId,
        int listId,
        [FromQuery] TaskListItemSearchOptions filters,
        [FromQuery] PageRequest page,
        CancellationToken cancellationToken,
        [FromQuery] string? beforeGroupHandle = null,
        [FromQuery] string? anchorGroupHandle = null) =>
        ForWorkspaceAsync(
            workspaceId,
            session => collections.GetListItemTagGroupsAsync(
                session.UserProfileId, workspaceId, listId, filters, page,
                cancellationToken, beforeGroupHandle, anchorGroupHandle),
            cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/item-tag-groups/items")]
    public Task<IActionResult> ListItemTagGroupItems(
        int workspaceId,
        int listId,
        [FromQuery] string groupHandle,
        [FromQuery] TaskListItemSearchOptions filters,
        [FromQuery] PageRequest page,
        CancellationToken cancellationToken,
        [FromQuery] int? anchorItemId = null,
        [FromQuery] int? beforeItemId = null) =>
        ForWorkspaceAsync(
            workspaceId,
            session => collections.GetListItemTagGroupItemsAsync(
                session.UserProfileId, workspaceId, listId, groupHandle, filters, page,
                cancellationToken, anchorItemId, beforeItemId),
            cancellationToken);
}
