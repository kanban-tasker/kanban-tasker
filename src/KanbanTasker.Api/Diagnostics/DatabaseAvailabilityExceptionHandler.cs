using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace KanbanTasker.Api.Diagnostics;

public sealed class DatabaseAvailabilityExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    private const int MaximumExceptionDepth = 8;

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (context.RequestAborted.IsCancellationRequested || !IsTransientPostgresFailure(exception)) return false;

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "5";
        context.Response.Headers.CacheControl = "no-store";
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Database services are temporarily unavailable.",
                Extensions = { ["code"] = "database_unavailable" }
            }
        });
        return true;
    }

    private static bool IsTransientPostgresFailure(Exception exception)
    {
        Exception? current = exception;
        for (var depth = 0; depth < MaximumExceptionDepth && current is not null; depth++, current = current.InnerException)
        {
            if (current is NpgsqlException postgres) return postgres.IsTransient;
        }

        return false;
    }
}
