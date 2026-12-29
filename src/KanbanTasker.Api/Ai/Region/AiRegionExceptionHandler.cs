using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Ai.Region;

public sealed class AiRegionExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AiRegionDeniedException denied)
        {
            return false;
        }

        var status = denied.Availability.Reason == AiAvailabilityDto.Unavailable ? 503 : 403;
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "private, no-store";
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = "Kora regional availability",
                Detail = denied.Message,
                Extensions =
                {
                    ["code"] = denied.Availability.Reason,
                    ["policyVersion"] = denied.Availability.PolicyVersion
                }
            }
        });
        return true;
    }
}
