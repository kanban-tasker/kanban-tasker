using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tags")]
    public Task<IActionResult> Tags(int workspaceId, [FromQuery] string? q, [FromQuery] PageRequest page,
        CancellationToken cancellationToken, [FromQuery] int? anchorTagId = null, [FromQuery] int? beforeTagId = null) => ForWorkspaceAsync(workspaceId,
            session => collections.GetTagsAsync(session.UserProfileId, workspaceId, q, page, cancellationToken, anchorTagId, beforeTagId), cancellationToken);

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tags/selection")]
    [RequestSizeLimit(16384)]
    public Task<IActionResult> TagSelection(int workspaceId, [FromBody] TagSelectionRequestDto request,
        CancellationToken cancellationToken) => ForWorkspaceAsync(workspaceId,
            session => collections.GetTagSelectionAsync(session.UserProfileId, workspaceId, request, cancellationToken), cancellationToken);
}
