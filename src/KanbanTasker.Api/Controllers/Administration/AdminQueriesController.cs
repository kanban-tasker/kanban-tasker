using KanbanTasker.Application.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin")]
[ServiceFilter(typeof(AdminQueryExceptionFilter))]
public sealed class AdminQueriesController(AdminQueryService service) : ApiControllerBase
{
    [HttpGet("context")]
    public IActionResult Context([FromServices] IHostEnvironment environment,
        [FromServices] KanbanTasker.Application.Billing.IBillingGateway billing) => Ok(new
    {
        billingEnabled = billing.IsEnabled,
        announcementAudienceMode = !billing.IsEnabled ? "allOnly"
            : billing.UsesManagedCatalog ? "managed" : "independent",
        displayName = User.Identity?.Name ?? User.FindFirst("name")?.Value ?? "Administrator",
        environment = environment.EnvironmentName
    });

    [HttpGet("users")]
    public async Task<IActionResult> Users(
        [FromQuery] string? search,
        [FromQuery] int? activeWithinDays,
        [FromQuery] int? createdWithinDays,
        [FromQuery] int? createdMoreThanDays,
        [FromQuery] string? signupPlatform,
        [FromQuery] string? lastSignInPlatform,
        [FromQuery] string? lastActivePlatform,
        [FromQuery] long? cursor,
        [FromQuery] int? pageSize,
        CancellationToken ct) =>
        Ok(await service.UsersAsync(search, activeWithinDays, cursor, pageSize, ct, createdWithinDays, createdMoreThanDays,
            signupPlatform, lastSignInPlatform, lastActivePlatform));

    [HttpGet("users/summary")]
    public async Task<IActionResult> UsersSummary(CancellationToken ct) =>
        Ok(await service.UsersSummaryAsync(ct));

    [HttpGet("users/{id:int}")]
    public async Task<IActionResult> UserDetail(int id, CancellationToken ct) =>
        Ok(await service.UserAsync(id, ct));

    [HttpGet("users/{id:int}/workspaces")]
    public async Task<IActionResult> Workspaces(
        int id,
        [FromQuery] long? cursor,
        [FromQuery] int? pageSize,
        CancellationToken ct) =>
        Ok(await service.WorkspacesAsync(id, cursor, pageSize, ct));

    [HttpGet("users/{id:int}/billing")]
    public async Task<IActionResult> Billing(int id, CancellationToken ct) =>
        Ok(await service.BillingAsync(id, ct));

    [HttpGet("feedback")]
    public async Task<IActionResult> Feedback(
        [FromQuery] string? status,
        [FromQuery] string? category,
        [FromQuery] int? userProfileId,
        [FromQuery] long? cursor,
        [FromQuery] int? pageSize,
        [FromQuery] string? priority,
        [FromQuery] string? duplicates,
        [FromQuery] long? duplicateOfId,
        CancellationToken ct) =>
        Ok(await service.FeedbackAsync(status, category, userProfileId, cursor, pageSize, ct, priority, duplicates, duplicateOfId));

    [HttpGet("announcements")]
    public async Task<IActionResult> Announcements(
        [FromQuery] string? status,
        [FromQuery] long? cursor,
        [FromQuery] int? pageSize,
        CancellationToken ct) =>
        Ok(await service.AnnouncementsAsync(status, cursor, pageSize, ct));

    [HttpGet("announcements/{id:long}")]
    public async Task<IActionResult> Announcement(long id, CancellationToken ct) =>
        Ok(await service.AnnouncementAsync(id, ct));
}
