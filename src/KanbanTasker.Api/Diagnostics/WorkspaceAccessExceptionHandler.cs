using KanbanTasker.Application.Workspaces;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Diagnostics;

/// <summary>Unknown and inaccessible workspace identifiers share one non-disclosing HTTP result.</summary>
public sealed class WorkspaceAccessExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not WorkspaceException { Code: WorkspaceException.NotFound }) return false;

        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Workspace not found.",
                Extensions = { ["code"] = WorkspaceException.NotFound }
            }
        });
        return true;
    }
}
