using KanbanTasker.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin/users")]
public sealed class AdminUsersController(IStoreReviewUserResolver resolver) : ApiControllerBase
{
    [HttpGet("resolve")]
    public async Task<IActionResult> Resolve(
        [FromQuery] string verifiedEmail,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await resolver.ResolveByVerifiedEmailAsync(
                verifiedEmail,
                HttpContext.TraceIdentifier,
                cancellationToken));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { code = "invalid_verified_email", message = exception.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { code = "verified_identity_not_found", message = "No exact verified identity match was found." });
        }
        catch (InvalidOperationException)
        {
            return Conflict(new { code = "verified_identity_ambiguous", message = "The exact verified identity match is ambiguous." });
        }
    }
}
