using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class AiExchangesController(
    IWorkspaceProvisioningService workspaces,
    IAiConversationMutationService conversations) : ApiControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/messages/send")]
    public Task<IActionResult> Send(int workspaceId, long conversationId, SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken) =>
        ExecuteAsync(workspaceId, session => conversations.SendIncrementalAsync(session, conversationId, request, cancellationToken), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/messages/status")]
    public Task<IActionResult> Status(int workspaceId, long conversationId, [FromQuery] string clientMessageId,
        CancellationToken cancellationToken) =>
        ExecuteAsync(workspaceId, session => conversations.GetExchangeStatusAsync(session, conversationId, clientMessageId, cancellationToken), cancellationToken);

    private async Task<IActionResult> ExecuteAsync<T>(int workspaceId, Func<WorkspaceSession, Task<T>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            var session = await workspaces.GetWorkspaceAsync(workspaceId, cancellationToken);
            return Ok(await action(session));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (WorkspaceException exception) when (exception.Code == WorkspaceException.NotFound)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (ArgumentException)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid AI message request",
                extensions: new Dictionary<string, object?> { ["code"] = "ai_request_invalid" });
        }
        catch (AiConversationConflictException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "AI request conflict", detail: exception.Message,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
        catch (BillingRecoveryUnavailableException)
        {
            Response.Headers.RetryAfter = "30";
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Accounting recovery is unavailable",
                extensions: new Dictionary<string, object?> { ["code"] = "billing_service_unavailable" });
        }
    }
}
