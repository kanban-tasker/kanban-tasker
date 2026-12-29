using Asp.Versioning;
using KanbanTasker.Api.Auth;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/account/deletion")]
[Authorize]
[AllowDuringAccountDeletion]
[TypeFilter(typeof(AccountDeletionOperationExceptionFilter))]
public sealed class AccountDeletionController(
    AccountDeletionOperationService operations,
    AccountDeletionAdmissionService admission,
    AccountDeletionStatusService status,
    AccountDeletionReceiptCookieService receiptCookies,
    BrowserSessionCookieService sessionCookies,
    BrowserOriginValidator origins) : ControllerBase
{
    [HttpGet("capabilities")]
    public IActionResult Capabilities() => Ok(new { durableDeletion = true, version = 1 });

    [HttpPost("operations")]
    public async Task<ActionResult<AccountDeletionOperationDto>> Begin(AccountDeletionRequestDto request,
        CancellationToken cancellationToken) => await PresentAsync(await operations.BeginAsync(request, cancellationToken), true, cancellationToken);

    [HttpGet("operations/current")]
    public async Task<ActionResult<AccountDeletionOperationDto>> Current(CancellationToken cancellationToken)
    {
        var operation = await operations.CurrentAsync(cancellationToken);
        return operation is null
            ? NotFound(new { code = "account_deletion_operation_not_found" })
            : await PresentAsync(operation, false, cancellationToken);
    }

    [AllowAnonymous]
    [ReadOnlyDeletionStatus]
    [HttpPost("operations/status")]
    public async Task<ActionResult<AccountDeletionOperationDto>> ReadStatus(AccountDeletionStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var cookieReceipt = receiptCookies.Read(Request);
        var useCookie = string.IsNullOrEmpty(request.StatusReceipt);
        if (useCookie && !origins.IsAllowed(Request.Headers.Origin.ToString()))
            return StatusCode(403, new { code = "origin_not_allowed" });

        var receipt = useCookie ? cookieReceipt : request.StatusReceipt;
        int? accountId = null;
        if (User.Identity?.IsAuthenticated == true)
        {
            accountId = await operations.ResolveAccountIdAsync(cancellationToken);
            if (accountId is null) return Unauthorized(new { code = "account_deletion_session_invalid" });
        }

        var result = await status.ReadAsync(receipt ?? string.Empty, cancellationToken, accountId);
        if (result.RetryAfterSeconds > 0) Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
        // Never clear the receipt here: the completed response may be lost in transit.
        return Ok(useCookie ? result with { StatusReceipt = null } : result);
    }

    [HttpPost("operations/reauthorize")]
    public async Task<ActionResult<AccountDeletionOperationDto>> Reauthorize(AccountDeletionResumeRequestDto request,
        CancellationToken cancellationToken) => await PresentAsync(
            await admission.ResumeAppleAsync(request, cancellationToken), true, cancellationToken);

    [HttpPost("operations/acknowledge")]
    public async Task<ActionResult<AccountDeletionOperationDto>> Acknowledge(AccountDeletionStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        var accountId = await operations.ResolveAccountIdAsync(cancellationToken);
        if (accountId is null) return Unauthorized(new { code = "account_deletion_session_invalid" });
        var useCookie = string.IsNullOrEmpty(request.StatusReceipt);
        if (useCookie && !origins.IsAllowed(Request.Headers.Origin.ToString()))
            return StatusCode(403, new { code = "origin_not_allowed" });
        var receipt = useCookie ? receiptCookies.Read(Request) : request.StatusReceipt;
        return await PresentAsync(await status.AcknowledgeAsync(receipt ?? string.Empty, accountId.Value, cancellationToken), false, cancellationToken);
    }

    private async Task<ActionResult<AccountDeletionOperationDto>> PresentAsync(AccountDeletionOperationEntity operation,
        bool accepted, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await status.IssueAsync(operation, cancellationToken);
        if (User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName)
        {
            if (result.StatusReceipt is { } receipt) receiptCookies.Append(Response, receipt, operation.CreatedAt);
            result = result with { StatusReceipt = null };
            if (result.Deleted) sessionCookies.Expire(Response);
        }
        if (result.RetryAfterSeconds > 0) Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
        return accepted && !result.Deleted ? StatusCode(202, result) : Ok(result);
    }
}
