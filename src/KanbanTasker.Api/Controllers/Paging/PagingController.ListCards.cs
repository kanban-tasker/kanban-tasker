using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/list-cards")]
    public Task<IActionResult> ListCards(
        int workspaceId,
        [FromQuery] TaskListItemSearchOptions filters,
        [FromQuery] PageRequest page,
        CancellationToken cancellationToken,
        [FromQuery] int? anchorListId = null,
        [FromQuery] int? beforeListId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetListCardsAsync(session.UserProfileId,
            workspaceId, filters, page, cancellationToken, anchorListId, beforeListId), cancellationToken);
}
