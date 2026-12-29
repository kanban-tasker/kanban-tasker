using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class AiController(
    IAiDirectChatService directChatService,
    IAiToolExecutor aiToolExecutor,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate,
    IAiConversationService aiConversationService,
    ICurrentUserAccessor currentUserAccessor,
    IApiAbuseEventLogger abuseEventLogger,
    KanbanTasker.Application.Ai.Region.IAiRegionalPolicy regionalPolicy) : ApiControllerBase
{
    [HttpPost("chat")]
    public async Task<ActionResult<AiChatResponse>> Chat(AiChatRequest request, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);
        return await ChatForSession(session, request, cancellationToken);
    }

    [HttpPost("actions/execute")]
    public async Task<ActionResult<AiToolResult>> ExecuteAction(AiToolCall request, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);
        return await ExecuteActionForSession(session, request, cancellationToken);
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/chat")]
    public async Task<ActionResult<AiChatResponse>> ChatForWorkspace(int workspaceId, AiChatRequest request, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        request = request with { WorkspaceId = workspaceId.ToString() };
        return await ChatForSession(session, request, cancellationToken);
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/actions/execute")]
    public async Task<ActionResult<AiToolResult>> ExecuteActionForWorkspace(int workspaceId, AiToolCall request, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        return await ExecuteActionForSession(session, AiToolCallWorkspaceScope.Apply(request, workspaceId), cancellationToken);
    }

    [HttpDelete("/api/v{version:apiVersion}/ai/conversations")]
    public async Task<IActionResult> DeleteAllConversations(CancellationToken cancellationToken)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        if (currentUser.UserProfileId is not { } userProfileId)
        {
            return Unauthorized();
        }

        await aiConversationService.DeleteAllForUserAsync(userProfileId, cancellationToken);
        return NoContent();
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations")]
    public async Task<ActionResult<AiConversationDetailDto>> CreateConversation(
        int workspaceId,
        CreateAiConversationRequestDto request,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        try
        {
            var conversation = await aiConversationService.CreateAsync(session, request, cancellationToken);
            return CreatedAtAction(nameof(GetConversation), new { workspaceId, conversationId = conversation.Id }, conversation);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}")]
    public async Task<ActionResult<AiConversationDetailDto>> GetConversation(
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        try
        {
            return Ok(await aiConversationService.GetAsync(session, conversationId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}")]
    public async Task<IActionResult> DeleteConversation(
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        await aiConversationService.DeleteAsync(session, conversationId, cancellationToken);
        return NoContent();
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/messages")]
    public async Task<ActionResult<SendAiConversationMessageResponseDto>> SendConversationMessage(
        int workspaceId,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        try
        {
            return Ok(await aiConversationService.SendMessageAsync(session, conversationId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (BillingGatewayException ex)
        {
            return BillingProblem(ex, releaseAttempted: true, durable: true);
        }
        catch (AiConversationConflictException ex)
        {
            return ConflictProblem(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/actions/{actionId:long}/execute")]
    public async Task<ActionResult<ExecuteAiConversationActionResponseDto>> ExecuteConversationAction(
        int workspaceId,
        long conversationId,
        long actionId,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        try
        {
            return Ok(await aiConversationService.ExecuteActionAsync(session, conversationId, actionId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AiConversationConflictException ex)
        {
            return ConflictProblem(ex);
        }
    }

    private ObjectResult ConflictProblem(AiConversationConflictException ex) => Problem(
        detail: ex.Message,
        statusCode: StatusCodes.Status409Conflict,
        title: "AI request conflict",
        extensions: new Dictionary<string, object?>
        {
            ["code"] = ex.Code,
            ["error"] = ex.Message
        });

    private async Task<ActionResult<AiChatResponse>> ChatForSession(
        WorkspaceSession session,
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var identity = ReadDirectRequestIdentity();
            Response.Headers["X-Kanban-AI-Request-Id"] = identity;
            return Ok(await directChatService.SendAsync(session, request, identity, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid AI request", detail: ex.Message);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (AiConversationConflictException ex) when (ex.InnerException is BillingGatewayException)
        {
            return BillingProblem((BillingGatewayException)ex.InnerException!, releaseAttempted: false, durable: true);
        }
        catch (AiConversationConflictException ex)
        {
            if (ex.Code == "ai_request_in_progress") Response.Headers.RetryAfter = "30";
            return ConflictProblem(ex);
        }
        catch (BillingGatewayException ex)
        {
            var isCreditLimit = ex.StatusCode == System.Net.HttpStatusCode.Conflict;
            if (isCreditLimit)
            {
                abuseEventLogger.Record(HttpContext, "ai_credit_denied", "limited", feature: "ai_credits");
            }

            return BillingProblem(ex, releaseAttempted: false, durable: true);
        }
    }

    private string ReadDirectRequestIdentity()
    {
        var values = Request.Headers["Idempotency-Key"];
        if (values.Count > 1) throw new ArgumentException("Supply exactly one Idempotency-Key header.");
        var identity = values.Count == 0 ? Guid.NewGuid().ToString("N") : values[0]!;
        _ = AiDirectChatService.IdentityHash(identity);
        return identity;
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/chat/status")]
    public async Task<ActionResult<AiDirectChatStatus>> DirectChatStatus(int workspaceId, [FromQuery] string requestId,
        CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        return await DirectChatStatusForSession(session, requestId, cancellationToken);
    }

    [HttpGet("chat/status")]
    public async Task<ActionResult<AiDirectChatStatus>> DefaultDirectChatStatus([FromQuery] string requestId, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);
        return await DirectChatStatusForSession(session, requestId, cancellationToken);
    }

    private async Task<ActionResult<AiDirectChatStatus>> DirectChatStatusForSession(WorkspaceSession session,
        string requestId, CancellationToken cancellationToken)
    {
        try
        {
            var status = await directChatService.GetStatusAsync(session, requestId, cancellationToken);
            if (status.RetryAfterSeconds is { } wait) Response.Headers.RetryAfter = wait.ToString();
            return Ok(status);
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid AI request", detail: ex.Message);
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
    }

    private ObjectResult BillingProblem(BillingGatewayException ex, bool releaseAttempted, bool durable = false)
    {
        Response.ForwardBillingRetryAfter(ex);
        var isCreditLimit = ex.StatusCode == System.Net.HttpStatusCode.Conflict;
        var statusCode = isCreditLimit
            ? StatusCodes.Status402PaymentRequired
            : ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable;
        var message = isCreditLimit
            ? "You're out of AI credits."
            : durable
                ? "AI accounting may still be completing. Check this request's status; do not resend with a new identity."
            : releaseAttempted
                ? "AI usage could not be finalized. Any reserved credits were released; please try again."
                : "Billing is temporarily unavailable. Please try again.";
        return Problem(
            detail: message,
            statusCode: statusCode,
            title: isCreditLimit ? "AI credits required" : "AI billing unavailable",
            extensions: new Dictionary<string, object?>
            {
                ["billingTraceId"] = ex.TraceId,
                ["feature"] = "ai_credits",
                ["billingState"] = isCreditLimit ? "limited" : "unavailable",
                ["code"] = isCreditLimit ? "ai_credits_insufficient" : ex.Code ?? "billing_unavailable",
                ["error"] = message
            });
    }

    private async Task<ActionResult<AiToolResult>> ExecuteActionForSession(
        WorkspaceSession session,
        AiToolCall request,
        CancellationToken cancellationToken)
    {
        try
        {
            await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(
                session.UserProfileId.ToString(),
                cancellationToken);
            await billingFeatureGate.EnsureAiAssistantAllowedAsync(
                session.UserProfileId.ToString(),
                cancellationToken);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }

        regionalPolicy.EnsureNewWorkAllowed();
        var result = await aiToolExecutor.ExecuteAsync(request, cancellationToken);
        return Ok(result);
    }

}
