using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns")]
    public Task<IActionResult> BoardColumns(int workspaceId, int boardId, [FromQuery] TaskSearchOptions filters,
        [FromQuery] PageRequest page, [FromQuery] BoardColumnPageAnchor anchor, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetBoardColumnsAsync(
            session.UserProfileId, workspaceId, boardId, filters, page, cancellationToken, anchor), cancellationToken);
}
