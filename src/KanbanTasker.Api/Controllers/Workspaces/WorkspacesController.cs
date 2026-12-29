using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class WorkspacesController(
    IWorkspaceProvisioningService workspaceProvisioningService,
    IWorkspaceLifecycleService workspaceLifecycleService,
    IWorkspacePackageExportService workspacePackageExportService,
    IBillingFeatureGate billingFeatureGate,
    IWorkspaceBootstrapService workspaceBootstrapService) : ApiControllerBase
{
    [HttpGet("{workspaceId:int}")]
    public async Task<ActionResult<WorkspaceDto>> Get(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await workspaceProvisioningService.GetWorkspaceDetailsAsync(workspaceId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPost("default")]
    public async Task<ActionResult<WorkspaceDto>> EnsureDefault(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspaceBootstrapService.EnsureDefaultWorkspaceAsync(cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPost]
    public async Task<ActionResult<WorkspaceDto>> Create(WorkspaceDto workspace, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await workspaceProvisioningService.CreateWorkspaceAsync(workspace, cancellationToken);
            return CreatedAtAction(nameof(Get), new { workspaceId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPatch("{workspaceId:int}")]
    public async Task<ActionResult<WorkspaceDto>> Update(int workspaceId, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspaceProvisioningService.UpdateWorkspaceAsync(workspaceId, workspace, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPost("{workspaceId:int}/archive")]
    public async Task<IActionResult> Archive(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            await workspaceProvisioningService.ArchiveWorkspaceAsync(workspaceId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpGet("{workspaceId:int}/deletion-impact")]
    public async Task<ActionResult<WorkspaceDeletionImpactDto>> GetDeletionImpact(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspaceLifecycleService.GetDeletionImpactAsync(workspaceId, cancellationToken));
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPost("{workspaceId:int}/exports")]
    public async Task<ActionResult<WorkspaceExportJobDto>> CreateExport(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            var job = await workspacePackageExportService.CreateAsync(workspaceId, cancellationToken);
            return AcceptedAtRoute(nameof(WorkspaceExportsController.GetJob), new { exportId = job.Id, version = "1" }, job);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpDelete("{workspaceId:int}")]
    public async Task<IActionResult> DeletePermanently(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            await workspaceLifecycleService.DeletePermanentlyAsync(workspaceId, cancellationToken);
            return NoContent();
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    [HttpPost("{workspaceId:int}/restore")]
    public async Task<ActionResult<WorkspaceDto>> Restore(int workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspaceProvisioningService.RestoreWorkspaceAsync(workspaceId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return WorkspaceProblem(ex);
        }
    }

    private ObjectResult WorkspaceProblem(WorkspaceException exception)
    {
        var statusCode = exception.Code switch
        {
            WorkspaceException.UserProfileNotFound => StatusCodes.Status401Unauthorized,
            WorkspaceException.NotFound => StatusCodes.Status404NotFound,
            WorkspaceException.MustBeArchived or
            WorkspaceException.DeletionInProgress or
            WorkspaceException.ExportInProgress or
            WorkspaceException.ExportNotReady or
            WorkspaceException.RestoreStateChanged => StatusCodes.Status409Conflict,
            WorkspaceException.ExportUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest
        };
        return StatusCode(statusCode, new
        {
            error = exception.Message,
            code = exception.Code
        });
    }
}
