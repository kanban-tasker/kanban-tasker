using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace KanbanTasker.Api.Controllers;

public sealed class AdminQueryExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            KanbanTasker.DataAccess.Repositories.Contracts.AdminDiagnosticsUnavailableException =>
                new ObjectResult(new { error = "Diagnostics are unavailable. Try again later." }) { StatusCode = 503 },
            KanbanTasker.DataAccess.Repositories.Contracts.AdminTriageConflictException =>
                new ConflictObjectResult(new { error = context.Exception.Message }),
            ArgumentException => new BadRequestObjectResult(new { error = context.Exception.Message }),
            KeyNotFoundException => new NotFoundObjectResult(new { error = context.Exception.Message }),
            _ => null
        };
        context.ExceptionHandled = context.Result != null;
    }
}
