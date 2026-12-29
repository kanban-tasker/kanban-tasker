using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class TasksController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/{stepId:int}")]
    public async Task<ActionResult<TaskStepDto>> ReadOwnedStep(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.GetStepAsync(workspaceId, taskId, stepId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/append")]
    [RequestSizeLimit(8192)]
    public async Task<ActionResult<TaskStepAppendResultDto>> AppendOwnedStep(int workspaceId, int taskId,
        TaskStepAppendRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.AppendStepAsync(workspaceId, taskId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
        catch (CollectionPageException ex)
        {
            var status = ex.Code switch
            {
                "paging_collection_changed" => StatusCodes.Status409Conflict,
                "paging_unavailable" => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status400BadRequest
            };
            return StatusCode(status, new { code = ex.Code, error = ex.Message });
        }
    }
}
