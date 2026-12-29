using Microsoft.AspNetCore.Mvc;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Hosting;

public sealed class RuntimeOwnershipMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IRuntimeAdmissionState ownership)
    {
        if (ownership.IsAvailable || context.Request.Path.Equals("/health/live", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        RequestFailureEvidence.CaptureCode(context, "runtime_ownership_unavailable");
        context.Response.Headers.RetryAfter = "5";
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "Service temporarily unavailable",
            Detail = "This server is not accepting requests. Please try again shortly."
        }, context.RequestAborted);
    }
}
