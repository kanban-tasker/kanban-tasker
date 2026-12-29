using KanbanTasker.Api.Auth;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Diagnostics;

public sealed class GoogleSignInUnavailableExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not GoogleSignInUnavailableException) return false;

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        // Configuration-disabled providers should not trigger an automatic retry loop.
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = GoogleSignInUnavailableException.SafeMessage,
                Extensions =
                {
                    ["code"] = GoogleSignInUnavailableException.Code,
                    ["message"] = GoogleSignInUnavailableException.SafeMessage
                }
            }
        });
        return true;
    }
}
