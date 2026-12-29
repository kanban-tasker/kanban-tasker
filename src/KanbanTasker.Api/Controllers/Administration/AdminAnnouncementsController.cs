using KanbanTasker.Application.Announcements;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin/announcements")]
public sealed class AdminAnnouncementsController(IAppAnnouncementService announcementService) : ApiControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var announcement = await announcementService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(AdminQueriesController.Announcement), "AdminQueries",
                new { version = "1", id = announcement.Id }, announcement);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPatch("{id:long}")]
    public async Task<IActionResult> Update(
        long id,
        [FromBody] UpdateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var announcement = await announcementService.UpdateAsync(id, request, cancellationToken);
            return Ok(announcement);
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

    [HttpPost("{id:long}/archive")]
    public async Task<IActionResult> Archive(long id, CancellationToken cancellationToken)
    {
        try
        {
            var announcement = await announcementService.ArchiveAsync(id, cancellationToken);
            return Ok(announcement);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
