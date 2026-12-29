using System.Text;
using System.Text.Json;
using KanbanTasker.Api.BillingEvents;
using KanbanTasker.Api.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.Controllers;

[ApiController]
[AllowAnonymous]
[EnableRateLimiting(ApiRateLimitPolicies.BillingEvents)]
[Route("internal/billing/events")]
public sealed class InternalBillingEventsController(
    BillingProductEventAuthenticator authenticator,
    BillingProductEventProcessor processor,
    ILogger<InternalBillingEventsController> logger) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    [HttpPost]
    public async Task<ActionResult<BillingProductEventResponse>> Post(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var rawBody = await reader.ReadToEndAsync(cancellationToken);

        var auth = await authenticator.ValidateAsync(Request, rawBody, cancellationToken);
        if (!auth.Accepted)
        {
            logger.LogWarning(
                "Billing product event rejected by auth. Reason={Reason}; RemoteIp={RemoteIp}",
                auth.Error,
                HttpContext.Connection.RemoteIpAddress?.ToString());
            return Unauthorized(new BillingProductEventResponse("rejected", auth.Error));
        }

        BillingProductEventEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<BillingProductEventEnvelope>(rawBody, JsonOptions);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Billing product event rejected because body was invalid JSON.");
            return BadRequest(new BillingProductEventResponse("rejected", "Invalid Billing event JSON."));
        }

        if (envelope is null)
        {
            return BadRequest(new BillingProductEventResponse("rejected", "Billing event body is required."));
        }

        var response = await processor.ProcessAsync(envelope, cancellationToken);
        if (response.Status == "rejected")
        {
            logger.LogWarning(
                "Billing product event rejected. EventId={EventId}; EventType={EventType}; Reason={Reason}",
                envelope.EventId,
                envelope.EventType,
                response.Message);
            return BadRequest(response);
        }

        if (response.Status == "failed")
        {
            logger.LogWarning(
                "Billing product event side effects failed. EventId={EventId}; EventType={EventType}; Reason={Reason}",
                envelope.EventId,
                envelope.EventType,
                response.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, response);
        }

        logger.LogInformation(
            "Billing product event processed. EventId={EventId}; EventType={EventType}; Status={Status}",
            envelope.EventId,
            envelope.EventType,
            response.Status);
        return Ok(response);
    }
}
