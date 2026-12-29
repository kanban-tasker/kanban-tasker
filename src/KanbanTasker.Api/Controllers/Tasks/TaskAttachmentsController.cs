using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/attachments")]
public sealed class TaskAttachmentsController(
    ITaskAttachmentService attachmentService,
    IApiAbuseEventLogger abuseEventLogger) : ApiControllerBase
{
    [HttpPost("uploads")]
    [EnableRateLimiting(ApiRateLimitPolicies.AttachmentUploadStart)]
    public async Task<ActionResult<AttachmentUploadSessionDto>> StartUpload(
        int workspaceId,
        int taskId,
        [FromBody] CreateAttachmentUploadRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "attachment_upload_start_attempted", "attempted");
            var session = await attachmentService.StartUploadAsync(workspaceId, taskId, request, cancellationToken);
            abuseEventLogger.Record(HttpContext, "attachment_upload_start_succeeded", "created");
            return CreatedAtAction(
                nameof(PagingController.TaskAttachments), "Paging",
                new { workspaceId, taskId, version = "1" },
                session);
        }
        catch (BillingFeatureDeniedException ex)
        {
            abuseEventLogger.RecordAttachmentDenied(HttpContext, ex.FeatureKey);
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            abuseEventLogger.RecordAttachmentDenied(HttpContext, ex.Code);
            return MapAttachmentError(ex);
        }
    }

    [HttpPost("{attachmentId:int}/complete")]
    public async Task<ActionResult<TaskAttachmentDto>> CompleteUpload(
        int workspaceId,
        int taskId,
        int attachmentId,
        [FromBody] CompleteAttachmentUploadRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await attachmentService.CompleteUploadAsync(workspaceId, taskId, attachmentId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    [HttpPost("{attachmentId:int}/cancel")]
    public async Task<IActionResult> CancelUpload(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            await attachmentService.CancelUploadAsync(workspaceId, taskId, attachmentId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    [HttpPost("{attachmentId:int}/download-link")]
    public async Task<ActionResult<AttachmentDownloadLinkDto>> DownloadLink(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await attachmentService.CreateDownloadLinkAsync(workspaceId, taskId, attachmentId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    [HttpDelete("{attachmentId:int}")]
    public async Task<IActionResult> Delete(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            await attachmentService.DeleteAsync(workspaceId, taskId, attachmentId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/attachments/{attachmentId:int}")]
    public async Task<IActionResult> DeleteById(
        int workspaceId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            await attachmentService.DeleteByIdAsync(workspaceId, attachmentId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AttachmentOperationException ex)
        {
            return MapAttachmentError(ex);
        }
    }

    private ObjectResult MapAttachmentError(AttachmentOperationException exception)
    {
        var status = exception.Code switch
        {
            "not_found" => StatusCodes.Status404NotFound,
            "attachments_not_included" => StatusCodes.Status402PaymentRequired,
            "attachment_storage_unavailable" => StatusCodes.Status503ServiceUnavailable,
            "file_too_large" => StatusCodes.Status413PayloadTooLarge,
            "quota_exceeded" => StatusCodes.Status409Conflict,
            "blocked_file_type" => StatusCodes.Status400BadRequest,
            "upload_expired" => StatusCodes.Status410Gone,
            "upload_not_pending" => StatusCodes.Status409Conflict,
            "upload_payload_conflict" => StatusCodes.Status409Conflict,
            "blob_not_found" => StatusCodes.Status409Conflict,
            "blob_size_mismatch" => StatusCodes.Status409Conflict,
            "sha256_mismatch" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };

        return StatusCode(status, new { error = exception.Message, code = exception.Code });
    }
}
