using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class TasksController
{
    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/{stepId:int}/completion")]
    [RequestSizeLimit(8192)]
    public Task<IActionResult> SetStepCompletion(int workspaceId, int taskId, int stepId,
        TaskStepCompletionRequestDto request, CancellationToken cancellationToken) =>
        MutateStepAsync(workspaceId, () => kanbanService.SetStepCompletionAsync(workspaceId, taskId, stepId, request, cancellationToken), cancellationToken);

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/{stepId:int}/title")]
    [RequestSizeLimit(8192)]
    public Task<IActionResult> RenameStep(int workspaceId, int taskId, int stepId,
        TaskStepTitleRequestDto request, CancellationToken cancellationToken) =>
        MutateStepAsync(workspaceId, () => kanbanService.RenameStepAsync(workspaceId, taskId, stepId, request, cancellationToken), cancellationToken);

    private async Task<IActionResult> MutateStepAsync(int workspaceId, Func<Task<TaskStepDto>> operation, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await operation());
        }
        catch (BillingFeatureDeniedException exception) { return PaymentRequired(exception); }
        catch (WorkspaceException exception) when (exception.Code == WorkspaceException.NotFound)
        {
            return NotFound(new { code = "step_not_found", error = "The checklist entry was not found." });
        }
        catch (CollectionPageException exception)
        {
            return StatusCode(exception.Code == "step_title_changed" ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest,
                new { code = exception.Code, error = exception.Message });
        }
    }
}
