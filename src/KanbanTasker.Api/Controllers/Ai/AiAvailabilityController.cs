using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.Controllers;

public sealed class AiAvailabilityController(IAiRegionalPolicy policy) : ApiControllerBase
{
    [AllowAnonymous]
    [HttpGet("/api/v{version:apiVersion}/ai/availability")]
    [EnableRateLimiting(ApiRateLimitPolicies.AiAvailability)]
    public ActionResult<AiAvailabilityDto> Get()
    {
        Response.Headers.CacheControl = "private, no-store";
        return Ok(policy.GetAvailability());
    }
}
