using KanbanTasker.Application.Announcements;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/announcements")]
public sealed class AnnouncementsController(IAppAnnouncementService announcementService) : ApiControllerBase
{
    [HttpGet("active")]
    public async Task<IActionResult> GetActive(CancellationToken cancellationToken)
    {
        var announcements = await announcementService.GetActiveAsync(cancellationToken);
        return Ok(announcements);
    }

    [HttpPost("{id:long}/dismiss")]
    public async Task<IActionResult> Dismiss(long id, CancellationToken cancellationToken)
    {
        try
        {
            await announcementService.DismissAsync(id, cancellationToken);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}
