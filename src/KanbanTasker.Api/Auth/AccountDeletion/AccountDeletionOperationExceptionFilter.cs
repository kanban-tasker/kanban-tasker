using System.Security.Cryptography;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Billing;
using KanbanTasker.Api.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace KanbanTasker.Api.Auth;

/// <summary>Deletion transport errors never expose encrypted payloads or provider exception messages.</summary>
public sealed class AccountDeletionOperationExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is BillingGatewayException billing)
        {
            context.HttpContext.Response.ForwardBillingRetryAfter(billing);
            var status = billing.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                ? StatusCodes.Status503ServiceUnavailable : (int)billing.StatusCode;
            Set(context, status, "account_deletion_dependency_unavailable",
                "Account deletion is temporarily unavailable. Check its status before retrying.");
            return;
        }

        var error = context.Exception switch
        {
            CryptographicException => (400, "account_deletion_receipt_invalid", "Deletion status receipt is invalid or expired."),
            AppleDeletionReauthorizationException => (401, AppleDeletionReauthorizationException.Code, "Fresh Apple sign-in is required."),
            UnauthorizedAccessException => (401, AppleDeletionReauthorizationException.Code, "Fresh authorization is required."),
            KeyNotFoundException => (404, "account_not_found", "Kanban account was not found."),
            AccountDeletionConfirmationException => (400, "account_deletion_confirmation_invalid", "Account deletion confirmation is invalid."),
            _ => (0, string.Empty, string.Empty)
        };
        if (error.Item1 != 0) Set(context, error.Item1, error.Item2, error.Item3);
    }

    private static void Set(ExceptionContext context, int status, string code, string message)
    {
        context.Result = new ObjectResult(new { code, message }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
