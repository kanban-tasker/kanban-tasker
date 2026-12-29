using System.Text.Json;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/notifications")]
public sealed class NotificationsController(
    INotificationService notificationService,
    IApiAbuseEventLogger abuseEventLogger) : ApiControllerBase
{
    [HttpGet("push/config")]
    public ActionResult<NotificationPushConfigDto> GetPushConfig() =>
        Ok(notificationService.GetPushConfig());

    [HttpGet("push/endpoints")]
    public async Task<ActionResult<IReadOnlyList<NotificationPushEndpointDto>>> GetPushEndpoints(CancellationToken cancellationToken) =>
        Ok(await notificationService.GetPushEndpointsAsync(cancellationToken));

    [HttpPost("push/endpoints")]
    [EnableRateLimiting(ApiRateLimitPolicies.PushRegistration)]
    public async Task<ActionResult<NotificationPushEndpointDto>> RegisterPushEndpoint(
        RegisterNotificationPushEndpointRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(
            HttpContext,
            "push_endpoint_registration_attempted",
            "attempted",
            provider: request.Provider,
            deviceType: request.DeviceType);
        try
        {
            var endpoint = await notificationService.RegisterPushEndpointAsync(request, cancellationToken);
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_registration_succeeded",
                "registered",
                provider: request.Provider,
                deviceType: request.DeviceType);
            return Ok(endpoint);
        }
        catch (ArgumentException ex)
        {
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_registration_failed",
                "bad_request",
                provider: request.Provider,
                deviceType: request.DeviceType);
            return BadRequest(new { error = ex.Message });
        }
        catch (JsonException)
        {
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_registration_failed",
                "bad_json",
                provider: request.Provider,
                deviceType: request.DeviceType);
            return BadRequest(new { error = "Invalid Web Push subscription JSON." });
        }
        catch (PushProviderUnavailableException ex)
        {
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_registration_failed",
                "provider_unavailable",
                provider: ex.Provider,
                deviceType: request.DeviceType);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = ex.Code,
                error = "Browser push reminders are unavailable on this Kanban backend."
            });
        }
    }

    [HttpPost("push/endpoints/unregister")]
    [EnableRateLimiting(ApiRateLimitPolicies.PushRegistration)]
    public async Task<IActionResult> UnregisterPushEndpoint(
        UnregisterNotificationPushEndpointRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(
            HttpContext,
            "push_endpoint_unregister_attempted",
            "attempted",
            provider: request.Provider);
        try
        {
            await notificationService.UnregisterPushEndpointAsync(request, cancellationToken);
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_unregister_succeeded",
                "unregistered",
                provider: request.Provider);
            return NoContent();
        }
        catch (ArgumentException ex)
        {
            abuseEventLogger.Record(
                HttpContext,
                "push_endpoint_unregister_failed",
                "bad_request",
                provider: request.Provider);
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("push/endpoints/{endpointId:long}")]
    [EnableRateLimiting(ApiRateLimitPolicies.PushRegistration)]
    public async Task<IActionResult> DeletePushEndpoint(long endpointId, CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "push_endpoint_delete_attempted", "attempted");
        await notificationService.DeletePushEndpointAsync(endpointId, cancellationToken);
        abuseEventLogger.Record(HttpContext, "push_endpoint_delete_succeeded", "deleted");
        return NoContent();
    }

    [HttpGet("preferences")]
    public Task<ActionResult<NotificationPreferencesDto>> GetPreferences(CancellationToken cancellationToken) =>
        PreferenceResponseAsync(() => notificationService.GetPreferencesAsync(cancellationToken));

    [HttpPatch("preferences")]
    public Task<ActionResult<NotificationPreferencesDto>> UpdatePreferences(
        UpdateNotificationPreferencesRequestDto request,
        CancellationToken cancellationToken) =>
        PreferenceResponseAsync(() => notificationService.UpdatePreferencesAsync(request, cancellationToken));

    private async Task<ActionResult<NotificationPreferencesDto>> PreferenceResponseAsync(
        Func<Task<NotificationPreferencesDto>> operation)
    {
        try
        {
            return Ok(await operation());
        }
        catch (UnauthorizedAccessException)
        {
            // Both first reads and updates acquire the profile lock, which rejects removed accounts.
            return Unauthorized();
        }
    }
}
