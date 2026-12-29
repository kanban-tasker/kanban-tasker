using KanbanTasker.Application.Feedback;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin/feedback")]
[ServiceFilter(typeof(AdminQueryExceptionFilter))]
public sealed class AdminFeedbackController(IUserFeedbackService feedbackService, KanbanTasker.Application.Admin.AdminQueryService admin) : ApiControllerBase
{
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken cancellationToken)
    {
        try
        {
            var feedback = await feedbackService.GetAdminDetailAsync(id, cancellationToken);
            await admin.AuditAsync("feedback.view", id, cancellationToken);
            return Ok(feedback);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPatch("{id:long}")]
    public async Task<IActionResult> UpdateStatus(
        long id,
        [FromBody] UpdateUserFeedbackStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var feedback = await feedbackService.UpdateStatusAsync(id, request, cancellationToken);
            return Ok(feedback);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("{id:long}/attachments/{attachmentId:long}/download-link")]
    public async Task<IActionResult> CreateAttachmentDownloadLink(
        long id,
        long attachmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await feedbackService.CreateAdminAttachmentDownloadLinkAsync(id, attachmentId, cancellationToken);
            await admin.AuditAsync("feedback.screenshot", attachmentId, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (FeedbackSubmissionException ex)
        {
            return BadRequest(new { error = ex.Message, code = ex.Code });
        }
    }
}
