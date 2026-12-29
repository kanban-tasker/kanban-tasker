using Microsoft.AspNetCore.Mvc;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Hosting;

public sealed class RuntimeServingMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, RuntimeServingState state, RuntimeProfile profile)
    {
        var path = context.Request.Path;
        var operational = path.Equals("/health/live", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/health/ready", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/health", StringComparison.OrdinalIgnoreCase);

        if (!profile.ServesProductApi && !operational)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!operational && (!state.IsInitialized || state.IsDraining))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            RequestFailureEvidence.CaptureCode(context, "runtime_serving_unavailable");
            context.Response.Headers.RetryAfter = "5";
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Service temporarily unavailable",
                Detail = "This server is not accepting new requests. Please try again shortly."
            }, context.RequestAborted);
            return;
        }

        await next(context);
    }
}
