using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/workspace-imports")]
public sealed class WorkspaceImportsController(
    IWorkspaceProvisioningService workspaceProvisioningService,
    IWorkspaceImportService workspaceImportService,
    IWorkspaceImportAttachmentPreflight attachmentPreflight,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpPost("attachments/capacity")]
    public async Task<ActionResult<WorkspaceImportAttachmentsCapacityDto>> CheckAttachmentCapacity(
        WorkspaceImportAttachmentsRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureUserWorkspaceAccessAllowedAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await attachmentPreflight.CheckAsync(request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
        catch (WorkspaceException ex) { return ImportError(ex); }
    }

    [HttpGet("capacity")]
    public async Task<ActionResult<WorkspaceImportCapacityDto>> GetCapacity(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureUserWorkspaceAccessAllowedAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await workspaceImportService.GetCapacityAsync(cancellationToken));
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
    }

    [HttpPost("operations")]
    public async Task<ActionResult<WorkspaceImportOperationResponseDto>> ImportOperation(
        WorkspaceImportOperationRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureUserWorkspaceAccessAllowedAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await workspaceImportService.ImportOperationAsync(request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
        catch (WorkspaceException ex) { return ImportError(ex); }
    }

    [HttpGet("operations/{operationId:guid}")]
    public async Task<ActionResult<WorkspaceImportOperationResponseDto>> GetOperation(Guid operationId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureUserWorkspaceAccessAllowedAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var result = await workspaceImportService.GetOperationAsync(operationId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
        catch (WorkspaceException ex) { return ImportError(ex); }
    }

    private ObjectResult ImportError(WorkspaceException error) => StatusCode(
        error.Code is WorkspaceException.ImportPayloadConflict or WorkspaceException.ImportTargetUnavailable or WorkspaceException.ImportReceiptInvalid
            ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest,
        new { error = error.Message, code = error.Code });

    [HttpPost]
    public async Task<ActionResult<WorkspaceImportResponseDto>> Import(
        WorkspaceImportRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureUserWorkspaceAccessAllowedAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await workspaceImportService.ImportAsync(request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException ex)
        {
            return StatusCode(
                ex.Code == WorkspaceException.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest,
                new { error = ex.Message, code = ex.Code });
        }
    }
}
