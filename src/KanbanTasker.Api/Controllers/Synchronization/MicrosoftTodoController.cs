using KanbanTasker.Api.Auth;
using KanbanTasker.Api.MicrosoftTodo;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Services.MicrosoftTodo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Web;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Claims;

namespace KanbanTasker.Api.Controllers;

[Route("api/v{version:apiVersion}/microsoft-todo")]
public sealed class MicrosoftTodoController(
    MicrosoftTodoCloudService microsoftTodoService,
    MicrosoftTodoConnectionService connectionService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate,
    IOptions<MicrosoftTodoOAuthOptions> microsoftTodoOptions,
    ILogger<MicrosoftTodoController> logger) : ApiControllerBase
{
    [HttpPost("connect")]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> StartConnect(
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            return Ok(await connectionService.CreateConnectUrlAsync(
                ReadUserId(User),
                request.ReturnUrl,
                request.ClientKind,
                cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Microsoft To Do connect is unavailable.");
            return MicrosoftTodoConnectionProblem("microsoft_todo_connection_unavailable", "Microsoft To Do connection is unavailable.");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                code = "invalid_return_url",
                message = ex.Message
            });
        }
    }

    [HttpGet("connect")]
    public async Task<IActionResult> Connect([FromQuery] string? returnUrl, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            var response = await connectionService.CreateConnectUrlAsync(
                ReadUserId(User),
                returnUrl ?? string.Empty,
                "web",
                cancellationToken);
            return Redirect(response.AuthorizeUrl);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Microsoft To Do connect is unavailable.");
            return MicrosoftTodoConnectionProblem("microsoft_todo_connection_unavailable", "Microsoft To Do connection is unavailable.");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                code = "invalid_return_url",
                message = ex.Message
            });
        }
    }

    [AllowAnonymous]
    [HttpGet("callback")]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        [FromQuery(Name = "error_uri")] string? errorUri,
        [FromQuery(Name = "error_codes")] string? errorCodes,
        [FromQuery(Name = "suberror")] string? suberror,
        CancellationToken cancellationToken)
    {
        string? returnUrl = null;
        if (!string.IsNullOrWhiteSpace(state))
        {
            returnUrl = await connectionService.TryGetReturnUrlAsync(state, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            logger.LogWarning(
                "Microsoft To Do connect callback failed with {Error}: {Description}. Suberror: {Suberror}. Error codes: {ErrorCodes}. Error URI: {ErrorUri}",
                error,
                errorDescription,
                suberror,
                errorCodes,
                errorUri);
            return RedirectOrContent(
                returnUrl,
                "connect_failed",
                "Microsoft To Do connection was canceled or failed. You can return to Kanban Tasker and try again.");
        }

        try
        {
            returnUrl = await connectionService.HandleCallbackAsync(
                code ?? string.Empty,
                state ?? string.Empty,
                cancellationToken);
            return ReturnMicrosoftTodoResult(AppendQuery(
                AppendQuery(returnUrl, "flow", "microsoft_todo"),
                "todoConnected",
                "1"));
        }
        catch (MicrosoftTodoConnectionConflictException ex)
        {
            logger.LogWarning(ex, "Microsoft To Do account is connected elsewhere.");
            return RedirectOrContent(
                returnUrl,
                "connection_conflict",
                "This Microsoft To Do account is already connected to another Kanban account.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Microsoft To Do connect callback failed.");
            return RedirectOrContent(
                returnUrl,
                "connect_failed",
                "Microsoft To Do connection failed. You can return to Kanban Tasker and try again.");
        }
    }

    [HttpGet("status")]
    public async Task<ActionResult<MicrosoftTodoStatusDto>> GetStatus(CancellationToken cancellationToken)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        return Ok(await connectionService.GetStatusAsync(userProfileId, cancellationToken));
    }

    [HttpDelete("connection")]
    public async Task<ActionResult<MicrosoftTodoStatusDto>> Disconnect(CancellationToken cancellationToken)
    {
        // Revoking an owned integration must remain possible after a downgrade or Billing outage.
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        return Ok(await connectionService.DisconnectAsync(userProfileId, cancellationToken));
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<MicrosoftTodoSnapshotDto>> Refresh(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            return Ok(await microsoftTodoService.RefreshAsync(cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    [HttpGet("lists")]
    public async Task<ActionResult<IReadOnlyList<MicrosoftTodoListCacheDto>>> GetLists(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            return Ok(await microsoftTodoService.GetListsAsync(cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    [HttpGet("tasks")]
    public async Task<ActionResult<IReadOnlyList<MicrosoftTodoTaskCacheDto>>> GetTasks(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            return Ok(await microsoftTodoService.GetTasksAsync(cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    [HttpPatch("tasks/{listId}/{taskId}/completion")]
    public async Task<ActionResult<MicrosoftTodoTaskCacheDto>> SetCompletion(
        string listId,
        string taskId,
        MicrosoftTodoCompletionRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(cancellationToken);
            return Ok(await microsoftTodoService.SetCompletedAsync(listId, taskId, request.IsCompleted, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    [HttpPost("tasks/{listId}/{taskId}/import")]
    public async Task<ActionResult<TaskDto>> ImportOne(
        string listId,
        string taskId,
        MicrosoftTodoAddOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(options.WorkspaceId, cancellationToken);
            return Ok(await microsoftTodoService.ImportAsync(listId, taskId, options, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    [HttpPost("import")]
    public async Task<ActionResult<MicrosoftTodoBulkResultDto>> ImportBulk(
        MicrosoftTodoBulkImportRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureMicrosoftTodoAccessAsync(request.Options.WorkspaceId, cancellationToken);
            return Ok(await microsoftTodoService.ImportBulkAsync(request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (Exception ex) when (IsMicrosoftTodoAuthException(ex))
        {
            return MicrosoftTodoAuthProblem(ex);
        }
    }

    private static bool IsMicrosoftTodoAuthException(Exception ex) =>
        ex is MicrosoftTodoConnectionBusyException ||
        ex is MicrosoftTodoConnectionRequiredException ||
        ex is MicrosoftTodoGraphException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } ||
        ex is MicrosoftIdentityWebChallengeUserException ||
        ex.Message.Contains("Microsoft To Do requires Microsoft sign-in", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("consent", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("interaction", StringComparison.OrdinalIgnoreCase);

    private async Task EnsureMicrosoftTodoAccessAsync(CancellationToken cancellationToken)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var accountId = userProfileId.ToString();
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(accountId, cancellationToken);
        await billingFeatureGate.EnsureMicrosoftTodoAllowedAsync(accountId, cancellationToken);
    }

    private async Task EnsureMicrosoftTodoAccessAsync(int workspaceId, CancellationToken cancellationToken)
    {
        var session = await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
        await billingFeatureGate.EnsureMicrosoftTodoAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
    }

    private ObjectResult MicrosoftTodoAuthProblem(Exception ex)
    {
        if (ex is MicrosoftTodoConnectionBusyException)
        {
            Response.Headers.RetryAfter = "1";
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "microsoft_todo_connection_updating",
                detail = "Microsoft To Do connection is updating. Please try again shortly.",
                status = StatusCodes.Status503ServiceUnavailable,
                traceId = HttpContext.TraceIdentifier
            });
        }

        if (ex is MicrosoftTodoConnectionRequiredException)
        {
            logger.LogInformation("Microsoft To Do connection is required before Graph can be called.");
        }
        else
        {
            logger.LogWarning(ex, "Microsoft To Do connection or permission is required before Graph can be called.");
        }

        return MicrosoftTodoConnectionProblem("microsoft_todo_connection_required", "Connect Microsoft To Do to import tasks.");
    }

    private ObjectResult MicrosoftTodoConnectionProblem(string code, string detail)
    {
        return StatusCode(
            StatusCodes.Status409Conflict,
            new
            {
                type = "https://kanbantasker.local/problems/microsoft-todo-auth",
                title = "Microsoft To Do needs connection",
                status = StatusCodes.Status409Conflict,
                detail,
                code,
                traceId = HttpContext.TraceIdentifier
            });
    }

    private static int ReadUserId(ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue("kt_uid") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        return int.TryParse(value, out var id) ? id : throw new UnauthorizedAccessException("Kanban session user id is missing.");
    }

    private static string AppendQuery(string returnUrl, string name, string value)
    {
        var separator = returnUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{returnUrl}{separator}{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}";
    }

    private IActionResult RedirectOrContent(string? returnUrl, string errorCode, string fallbackMessage)
    {
        return string.IsNullOrWhiteSpace(returnUrl)
            ? Content(fallbackMessage, "text/plain")
            : ReturnMicrosoftTodoResult(AppendQuery(
                AppendQuery(returnUrl, "flow", "microsoft_todo"),
                "todoError",
                errorCode));
    }

    private IActionResult ReturnMicrosoftTodoResult(string target)
    {
        var allowedReturnUrls = microsoftTodoOptions.Value.AllowedReturnUrls;
        if (!ExternalAppReturnPage.CanHandle(target, allowedReturnUrls))
        {
            return Redirect(target);
        }

        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";
        Response.Headers.Append("Referrer-Policy", "no-referrer");
        Response.Headers.Append(
            "Content-Security-Policy",
            "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'");
        return Content(ExternalAppReturnPage.Create(target, allowedReturnUrls), "text/html; charset=utf-8");
    }
}
