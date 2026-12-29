using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/workspace-exports")]
public sealed class WorkspaceExportsController(
    IWorkspaceExportService workspaceExportService,
    IWorkspacePackageExportService workspacePackageExportService,
    ITaskAttachmentService attachmentService) : ApiControllerBase
{
    [HttpGet("offboarding")]
    public async Task<ActionResult<IReadOnlyList<WorkspaceImportRequestDto>>> Offboarding(CancellationToken cancellationToken)
    {
        return Ok(await workspaceExportService.ExportCurrentUserWorkspacesAsync(cancellationToken));
    }

    [HttpPost("offboarding/attachments/{attachmentId:int}/download-link")]
    public async Task<ActionResult<AttachmentDownloadLinkDto>> CreateOffboardingAttachmentDownloadLink(
        int attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await attachmentService.CreateOffboardingDownloadLinkAsync(attachmentId, cancellationToken));
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    [HttpGet("{exportId:guid}", Name = nameof(GetJob))]
    public async Task<ActionResult<WorkspaceExportJobDto>> GetJob(Guid exportId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspacePackageExportService.GetAsync(exportId, cancellationToken));
        }
        catch (WorkspaceException ex)
        {
            return MapWorkspaceError(ex);
        }
    }

    [HttpPost("{exportId:guid}/download-link")]
    public async Task<ActionResult<WorkspaceExportDownloadLinkDto>> CreateDownloadLink(Guid exportId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workspacePackageExportService.CreateDownloadLinkAsync(exportId, cancellationToken));
        }
        catch (WorkspaceException ex)
        {
            return MapWorkspaceError(ex);
        }
    }

    [HttpDelete("{exportId:guid}")]
    public async Task<IActionResult> Cancel(Guid exportId, CancellationToken cancellationToken)
    {
        try
        {
            await workspacePackageExportService.CancelAsync(exportId, cancellationToken);
            return NoContent();
        }
        catch (WorkspaceException ex)
        {
            return MapWorkspaceError(ex);
        }
    }

    private ObjectResult MapAttachmentError(AttachmentOperationException exception)
    {
        var status = exception.Code switch
        {
            "not_found" => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status400BadRequest
        };

        return StatusCode(status, new { error = exception.Message, code = exception.Code });
    }

    private ObjectResult MapWorkspaceError(WorkspaceException exception)
    {
        var status = exception.Code switch
        {
            WorkspaceException.NotFound => StatusCodes.Status404NotFound,
            WorkspaceException.ExportUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict
        };
        return StatusCode(status, new { error = exception.Message, code = exception.Code });
    }
}
