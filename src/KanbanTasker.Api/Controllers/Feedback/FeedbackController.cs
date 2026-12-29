using KanbanTasker.Application.Feedback;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "ApiAccess")]
[Route("api/v{version:apiVersion}/feedback")]
public sealed class FeedbackController(IUserFeedbackService feedbackService) : ApiControllerBase
{
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(CancellationToken cancellationToken) =>
        Ok(await feedbackService.GetConfigAsync(cancellationToken));

    [HttpPost("submissions")]
    public async Task<IActionResult> CreateSubmission(
        [FromBody] CreateFeedbackSubmissionRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await feedbackService.CreateSubmissionAsync(request, cancellationToken));
        }
        catch (Exception ex) when (TryMapException(ex, out var result))
        {
            return result!;
        }
    }

    [HttpPost("{id:long}/complete")]
    public async Task<IActionResult> Complete(long id, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await feedbackService.CompleteSubmissionAsync(id, cancellationToken));
        }
        catch (Exception ex) when (TryMapException(ex, out var result))
        {
            return result!;
        }
    }

    [HttpPost("{id:long}/cancel")]
    public async Task<IActionResult> Cancel(long id, CancellationToken cancellationToken)
    {
        try
        {
            await feedbackService.CancelSubmissionAsync(id, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) when (TryMapException(ex, out var result))
        {
            return result!;
        }
    }

    [HttpPost]
    public async Task<IActionResult> Submit(
        [FromBody] SubmitUserFeedbackRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var feedback = await feedbackService.SubmitAsync(request, cancellationToken);
            return Ok(feedback);
        }
        catch (FeedbackThrottledException ex)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    private bool TryMapException(Exception exception, out IActionResult? result)
    {
        result = exception switch
        {
            FeedbackThrottledException ex => StatusCode(StatusCodes.Status429TooManyRequests, new { error = ex.Message, code = "feedback_rate_limited" }),
            FeedbackSubmissionException ex when ex.Code is "feedback_submission_conflict" or "feedback_submission_in_progress" => Conflict(new { error = ex.Message, code = ex.Code }),
            FeedbackSubmissionException ex when ex.Code is "feedback_image_too_large" or "feedback_images_too_large" => StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = ex.Message, code = ex.Code }),
            FeedbackSubmissionException ex when ex.Code is "invalid_feedback_image" or "duplicate_feedback_image" => UnprocessableEntity(new { error = ex.Message, code = ex.Code }),
            FeedbackSubmissionException ex when ex.Code == "feedback_images_unavailable" => StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message, code = ex.Code }),
            FeedbackSubmissionException ex when ex.Code == "feedback_upload_expired" => StatusCode(StatusCodes.Status410Gone, new { error = ex.Message, code = ex.Code }),
            FeedbackSubmissionException ex => BadRequest(new { error = ex.Message, code = ex.Code }),
            ArgumentException ex => BadRequest(new { error = ex.Message }),
            KeyNotFoundException => NotFound(),
            _ => null
        };
        return result != null;
    }
}
