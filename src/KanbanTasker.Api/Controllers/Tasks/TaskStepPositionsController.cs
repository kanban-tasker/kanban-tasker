using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class TaskStepPositionsController(
    TaskStepPositionService positions,
    IWorkspaceProvisioningService workspaces,
    IBillingFeatureGate billing) : ApiControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/{stepId:int}/position")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Move(int workspaceId, int taskId, int stepId,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var session = await EnsureWorkspaceAccessAsync(workspaceId, workspaces, billing, cancellationToken);
            return Ok(await positions.MoveAsync(session.UserProfileId, workspaceId, taskId, stepId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (WorkspaceException)
        {
            return NotFound(new { code = "paging_resource_not_found", error = "The checklist entry was not found." });
        }
        catch (CollectionPageException exception)
        {
            var status = exception.Code switch
            {
                "paging_collection_changed" => StatusCodes.Status409Conflict,
                "paging_resource_not_found" => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest
            };
            return StatusCode(status, new { code = exception.Code, error = exception.Message });
        }
    }
}
