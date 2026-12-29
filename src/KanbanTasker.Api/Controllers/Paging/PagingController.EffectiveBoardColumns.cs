using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/effective-columns")]
    public Task<IActionResult> EffectiveBoardColumns(int workspaceId, int boardId, [FromQuery] TaskSearchOptions filters,
        [FromQuery] PageRequest page, CancellationToken cancellationToken, [FromQuery] int? anchorColumnId = null,
        [FromQuery] int? beforeColumnId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetEffectiveBoardColumnsAsync(
            session.UserProfileId, workspaceId, boardId, filters, page, cancellationToken, anchorColumnId, beforeColumnId), cancellationToken);
}
