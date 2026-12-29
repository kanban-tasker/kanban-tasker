using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/metadata")]
    public Task<IActionResult> TaskMetadata(int workspaceId, int taskId, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId,
            session => collections.GetTaskMetadataAsync(session.UserProfileId, workspaceId, taskId, cancellationToken),
            cancellationToken);
}
