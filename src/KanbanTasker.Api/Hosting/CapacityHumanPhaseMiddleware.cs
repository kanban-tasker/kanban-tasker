using KanbanTasker.Api.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Hosting;

public sealed class CapacityHumanPhaseMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, CapacityHumanPhasePolicy policy)
    {
        if (policy.IsOpen || IsOperational(context.Request))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        RequestFailureEvidence.CaptureCode(context, "capacity_human_phase_closed");
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "Service unavailable",
            Detail = "This qualification phase is not accepting new requests."
        }, context.RequestAborted);
    }

    private static bool IsOperational(HttpRequest request) => HttpMethods.IsGet(request.Method)
        && !request.PathBase.HasValue
        && request.Path.Value is "/health/live" or "/health/ready" or "/health";
}
