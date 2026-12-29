using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class TagsController(
    IWorkspaceKanbanService kanbanService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpPost]
    public async Task<ActionResult<TaskTagDto>> Save(TaskTagDto tag, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var saved = await kanbanService.SaveTagAsync(tag, cancellationToken);
            return CreatedAtAction(nameof(PagingController.Tags), "Paging", new { workspaceId = saved.WorkspaceId, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tags")]
    public async Task<ActionResult<TaskTagDto>> SaveForWorkspace(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            tag.WorkspaceId = workspaceId;
            var saved = await kanbanService.SaveTagAsync(workspaceId, tag, cancellationToken);
            return CreatedAtAction(nameof(PagingController.Tags), "Paging", new { workspaceId, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPatch("{tagId:int}")]
    public async Task<ActionResult<TaskTagDto>> Update(int tagId, TaskTagDto tag, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            tag.Id = tagId;
            return Ok(await kanbanService.SaveTagAsync(tag, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tags/{tagId:int}")]
    public async Task<ActionResult<TaskTagDto>> UpdateForWorkspace(int workspaceId, int tagId, TaskTagDto tag, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            tag.Id = tagId;
            tag.WorkspaceId = workspaceId;
            return Ok(await kanbanService.SaveTagAsync(workspaceId, tag, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("{tagId:int}")]
    public async Task<IActionResult> Delete(int tagId, [FromQuery] bool removeFromTasks = true, CancellationToken cancellationToken = default)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteTagAsync(tagId, removeFromTasks, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tags/{tagId:int}")]
    public async Task<IActionResult> DeleteForWorkspace(int workspaceId, int tagId, [FromQuery] bool removeFromTasks = true, CancellationToken cancellationToken = default)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteTagAsync(workspaceId, tagId, removeFromTasks, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }
}
