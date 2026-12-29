using KanbanTasker.Application.Account;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize]
[AllowDuringAccountDeletion]
public sealed class AccountController(
    AccountDeletionService accountDeletionService,
    BrowserSessionCookieService browserCookies,
    AccountDeletionOperationService deletionOperations,
    AccountDeletionStatusService deletionStatus,
    AccountDeletionReceiptCookieService deletionCookies) : ApiControllerBase
{
    [HttpGet("deletion")]
    public async Task<ActionResult<AccountDeletionSummaryDto>> GetDeletionSummary(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await accountDeletionService.GetSummaryAsync(cancellationToken));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new
            {
                code = "account_not_found",
                message = "Kanban account was not found."
            });
        }
        catch (BillingGatewayException ex)
        {
            Response.ForwardBillingRetryAfter(ex);
            return Problem(
                title: "Account deletion summary could not be loaded",
                detail: ex.Detail,
                statusCode: ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? StatusCodes.Status503ServiceUnavailable : (int)ex.StatusCode,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = ex.Code ?? "billing_account_deletion_summary_failed",
                    ["billingTraceId"] = ex.TraceId
                });
        }
    }

    [HttpPost("deletion")]
    public async Task<ActionResult<AccountDeletionResultDto>> DeleteAccount(
        AccountDeletionRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var operation = await deletionOperations.BeginLegacyAsync(request, cancellationToken);
            var status = await deletionStatus.IssueAsync(operation, cancellationToken);
            Response.Headers.CacheControl = "no-store";
            if (!status.Deleted)
            {
                if (User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName
                    && status.StatusReceipt is { } receipt)
                    deletionCookies.Append(Response, receipt, operation.CreatedAt);
                Response.Headers.RetryAfter = "30";
                return Conflict(new
                {
                    code = "account_deletion_in_progress",
                    message = "Account deletion is in progress. Check its status before retrying.",
                    deleted = false
                });
            }
            var billingResult = await deletionOperations.ReadCompletedBillingResultAsync(operation, cancellationToken);
            if (User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName)
            {
                browserCookies.Expire(Response);
            }

            return Ok(new AccountDeletionResultDto(true,
                "Your Kanban account was deleted (or was already deleted).", billingResult,
                status.Warnings ?? [], status.WarningCodes ?? []));
        }
        catch (AppleDeletionReauthorizationException ex)
        {
            return Unauthorized(new
            {
                code = AppleDeletionReauthorizationException.Code,
                message = ex.Message
            });
        }
        catch (AccountDeletionPendingException ex)
        {
            Response.Headers.RetryAfter = "30";
            return Conflict(new { code = "account_deletion_in_progress", message = ex.Message });
        }
        catch (AccountDeletionConfirmationException ex)
        {
            return BadRequest(new
            {
                code = "account_deletion_confirmation_invalid",
                message = ex.Message
            });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new
            {
                code = "account_not_found",
                message = "Kanban account was not found."
            });
        }
        catch (BillingGatewayException ex)
        {
            Response.ForwardBillingRetryAfter(ex);
            return Problem(
                title: "Account deletion could not be completed",
                detail: ex.Detail,
                statusCode: ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? StatusCodes.Status503ServiceUnavailable : (int)ex.StatusCode,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = ex.Code ?? "billing_account_deletion_failed",
                    ["billingTraceId"] = ex.TraceId
                });
        }
    }
}
