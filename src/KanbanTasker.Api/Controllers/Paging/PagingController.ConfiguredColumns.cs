using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/configured-columns")]
    public Task<IActionResult> ConfiguredColumns(int workspaceId, int boardId, [FromQuery] string? query,
        [FromQuery] PageRequest page, CancellationToken cancellationToken, [FromQuery] int? anchorColumnId = null,
        [FromQuery] int? beforeColumnId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetConfiguredColumnsAsync(
            session.UserProfileId, workspaceId, boardId, query, page, cancellationToken, anchorColumnId, beforeColumnId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/configured-columns/selection")]
    public Task<IActionResult> ConfiguredColumnSelection(int workspaceId, int boardId, [FromQuery] string? name,
        CancellationToken cancellationToken, [FromQuery] int? columnId = null)
    {
        // MVC normalizes an explicit empty string to null; retain its presence for exclusive-selector validation.
        if (columnId.HasValue && Request.Query.ContainsKey("name")) name ??= string.Empty;
        return ForWorkspaceAsync(workspaceId,
            session => collections.GetConfiguredColumnSelectionAsync(session.UserProfileId, workspaceId, boardId, name,
                cancellationToken, columnId), cancellationToken);
    }
}
