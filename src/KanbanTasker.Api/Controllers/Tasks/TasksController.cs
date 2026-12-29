using System.Diagnostics;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class TasksController(
    IWorkspaceKanbanService kanbanService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate,
    ITaskSaveWorkflow taskSaveWorkflow,
    ILogger<TasksController> logger) : ApiControllerBase
{
    private const long SlowTaskSaveWarningMs = 1000;

    [HttpGet("{taskId:int}")]
    public async Task<ActionResult<TaskDto>> Get(int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var task = await kanbanService.GetTaskAsync(taskId, cancellationToken);
            return task == null ? NotFound() : Ok(task);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}")]
    public async Task<ActionResult<TaskDto>> GetForWorkspace(int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var task = await kanbanService.GetTaskAsync(workspaceId, taskId, cancellationToken);
            return task == null ? NotFound() : Ok(task);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost]
    public async Task<ActionResult<TaskDto>> Save(TaskDto task, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await SaveTaskWithTimingAsync(
                "create",
                0,
                task.Id,
                ct => taskSaveWorkflow.SaveAsync(task, ct),
                cancellationToken);
            return CreatedAtAction(nameof(Get), new { taskId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks")]
    public async Task<ActionResult<TaskDto>> SaveForWorkspace(int workspaceId, TaskDto task, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await SaveTaskWithTimingAsync(
                "create",
                workspaceId,
                task.Id,
                ct => taskSaveWorkflow.SaveAsync(workspaceId, task, ct),
                cancellationToken);
            return CreatedAtAction(nameof(GetForWorkspace), new { workspaceId, taskId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpPatch("{taskId:int}")]
    public async Task<ActionResult<TaskDto>> Update(int taskId, TaskDto task, CancellationToken cancellationToken)
    {
        try
        {
            task.Id = taskId;
            var saved = await SaveTaskWithTimingAsync(
                "update",
                0,
                taskId,
                ct => taskSaveWorkflow.SaveAsync(task, ct),
                cancellationToken);
            return Ok(saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}")]
    public async Task<ActionResult<TaskDto>> UpdateForWorkspace(int workspaceId, int taskId, TaskDto task, CancellationToken cancellationToken)
    {
        try
        {
            task.Id = taskId;
            var saved = await SaveTaskWithTimingAsync(
                "update",
                workspaceId,
                taskId,
                ct => taskSaveWorkflow.SaveAsync(workspaceId, task, ct),
                cancellationToken);
            return Ok(saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    private async Task<TaskDto> SaveTaskWithTimingAsync(
        string operation,
        int workspaceId,
        int taskId,
        Func<CancellationToken, Task<TaskSaveOutcome>> saveTaskAsync,
        CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        var outcome = await saveTaskAsync(cancellationToken);
        var saved = outcome.Task;
        var accessMs = outcome.AccessMilliseconds;
        var saveMs = outcome.SaveMilliseconds;
        var wakeupNudgeMs = outcome.ReminderRefreshMilliseconds;

        var totalMs = total.ElapsedMilliseconds;
        if (totalMs >= SlowTaskSaveWarningMs)
        {
            logger.LogWarning(
                "Task {Operation} was slow. WorkspaceId={WorkspaceId}; TaskId={TaskId}; AccessMs={AccessMs}; SaveMs={SaveMs}; ReminderWakeupNudgeMs={ReminderWakeupNudgeMs}; TotalMs={TotalMs}; SlowThresholdMs={SlowThresholdMs}",
                operation,
                workspaceId,
                saved.Id > 0 ? saved.Id : taskId,
                accessMs,
                saveMs,
                wakeupNudgeMs,
                totalMs,
                SlowTaskSaveWarningMs);
        }
        else
        {
            logger.LogDebug(
                "Task {Operation} completed. WorkspaceId={WorkspaceId}; TaskId={TaskId}; AccessMs={AccessMs}; SaveMs={SaveMs}; ReminderWakeupNudgeMs={ReminderWakeupNudgeMs}; TotalMs={TotalMs}",
                operation,
                workspaceId,
                saved.Id > 0 ? saved.Id : taskId,
                accessMs,
                saveMs,
                wakeupNudgeMs,
                totalMs);
        }

        return saved;
    }

    [HttpPost("{taskId:int}/move")]
    public async Task<ActionResult<MoveTaskResultDto>> Move(int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.MoveTaskAsync(taskId, request, cancellationToken));
        }
        catch (CollectionPageException ex)
        {
            return TaskMovePagingProblem(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/move")]
    public async Task<ActionResult<MoveTaskResultDto>> MoveForWorkspace(int workspaceId, int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.MoveTaskAsync(workspaceId, taskId, request, cancellationToken));
        }
        catch (CollectionPageException ex)
        {
            return TaskMovePagingProblem(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    private ObjectResult TaskMovePagingProblem(CollectionPageException exception) =>
        StatusCode(exception.Code == "paging_collection_changed" ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest,
            new { code = exception.Code, error = exception.Message });

    [HttpPost("{taskId:int}/archive")]
    public async Task<IActionResult> Archive(int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ArchiveTaskAsync(taskId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/archive")]
    public async Task<IActionResult> ArchiveForWorkspace(int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ArchiveTaskAsync(workspaceId, taskId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("{taskId:int}")]
    public async Task<IActionResult> Delete(int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteTaskAsync(taskId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}")]
    public async Task<IActionResult> DeleteForWorkspace(int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteTaskAsync(workspaceId, taskId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{taskId:int}/steps")]
    public async Task<ActionResult<TaskStepDto>> SaveStep(int taskId, TaskStepDto step, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            step.TaskId = taskId;
            return Ok(await kanbanService.SaveStepAsync(step, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps")]
    public async Task<ActionResult<TaskStepDto>> SaveStepForWorkspace(int workspaceId, int taskId, TaskStepDto step, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            step.TaskId = taskId;
            return Ok(await kanbanService.SaveStepAsync(workspaceId, step, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("{taskId:int}/steps/{stepId:int}")]
    public async Task<IActionResult> DeleteStep(int taskId, int stepId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteStepAsync(taskId, stepId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [Obsolete("Use the workspace-scoped checklist reorder route.")]
    [HttpPost("/api/v{version:apiVersion}/tasks/{taskId:int}/steps/reorder")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReorderSteps(
        int taskId,
        [FromBody] IReadOnlyList<int> orderedStepIds,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ReorderStepsAsync(taskId, orderedStepIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/reorder")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReorderStepsForWorkspace(
        int workspaceId,
        int taskId,
        [FromBody] ReorderTaskStepsRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ReorderStepsAsync(workspaceId, taskId, request.OrderedStepIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps/{stepId:int}")]
    public async Task<IActionResult> DeleteStepForWorkspace(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteStepAsync(workspaceId, taskId, stepId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{taskId:int}/activity")]
    public async Task<ActionResult<TaskActivityEntryDto>> AddActivity(int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.AddActivityAsync(taskId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/activity")]
    public async Task<ActionResult<TaskActivityEntryDto>> AddActivityForWorkspace(int workspaceId, int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.AddActivityAsync(workspaceId, taskId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPatch("{taskId:int}/activity/{activityId:int}")]
    public async Task<ActionResult<TaskActivityEntryDto>> UpdateActivity(int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.UpdateActivityAsync(taskId, activityId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/activity/{activityId:int}")]
    public async Task<ActionResult<TaskActivityEntryDto>> UpdateActivityForWorkspace(int workspaceId, int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await kanbanService.UpdateActivityAsync(workspaceId, taskId, activityId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{taskId:int}/activity/{activityId:int}")]
    public async Task<IActionResult> DeleteActivity(int taskId, int activityId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteActivityAsync(taskId, activityId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/activity/{activityId:int}")]
    public async Task<IActionResult> DeleteActivityForWorkspace(int workspaceId, int taskId, int activityId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteActivityAsync(workspaceId, taskId, activityId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }
}
