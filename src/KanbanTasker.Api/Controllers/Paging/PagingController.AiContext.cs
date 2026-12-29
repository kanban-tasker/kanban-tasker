using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/workspace-context")]
    public Task<IActionResult> WorkspaceAiContext(int workspaceId, [FromQuery] AiWorkspaceContextQuery query,
        CancellationToken cancellationToken) => ForWorkspaceAsync(workspaceId, async session =>
        {
            await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
            return await collections.GetAiWorkspaceContextAsync(session.UserProfileId, workspaceId, query, cancellationToken);
        }, cancellationToken);
}
