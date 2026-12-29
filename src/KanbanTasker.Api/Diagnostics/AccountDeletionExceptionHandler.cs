using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Diagnostics;

/// <summary>Accepted deletion rejects new work without disguising the account fence as a server failure.</summary>
public sealed class AccountDeletionExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AccountDeletionAdmissionException) return false;
        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        httpContext.Response.Headers.RetryAfter = "30";
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Account deletion is in progress.",
                Extensions = { ["code"] = "account_deletion_in_progress" }
            }
        });
        return true;
    }
}
