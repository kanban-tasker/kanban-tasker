using Asp.Versioning;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Workspaces;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/[controller]")]
public abstract class ApiControllerBase : ControllerBase
{
    protected async Task EnsureWorkspaceAccessAsync(
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken)
    {
        await WorkspaceAccessService.GetDefaultWorkspaceAsync(
            workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    protected async Task<int> EnsureUserWorkspaceAccessAllowedAsync(
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken)
    {
        return await WorkspaceAccessService.GetOrProvisionUserProfileIdAsync(
            workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    protected async Task<WorkspaceSession> EnsureWorkspaceAccessAsync(
        int workspaceId,
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken)
    {
        return await WorkspaceAccessService.GetWorkspaceAsync(
            workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    protected ObjectResult PaymentRequired(BillingFeatureDeniedException exception)
    {
        if (exception.InnerException is BillingGatewayException gatewayException &&
            gatewayException.StatusCode is System.Net.HttpStatusCode.TooManyRequests
                or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            return BillingProblem(gatewayException);
        }

        if (exception.BillingState == "unavailable")
        {
            SafeTelemetry.RecordHandledProblem(HttpContext, "billing_service_unavailable");
            return Problem(
                detail: exception.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Billing temporarily unavailable",
                extensions: new Dictionary<string, object?>
                {
                    ["billingState"] = "unavailable",
                    ["code"] = "billing_service_unavailable"
                });
        }

        HttpContext.RequestServices.GetService<IApiAbuseEventLogger>()
            ?.RecordFeatureDenied(HttpContext, exception);

        return StatusCode(
            StatusCodes.Status402PaymentRequired,
            new
            {
                error = exception.Message,
                feature = exception.FeatureKey,
                billingState = exception.BillingState
            });
    }

    protected ObjectResult BillingProblem(BillingGatewayException exception)
    {
        SafeTelemetry.RecordHandledProblem(HttpContext, exception.Code);
        Response.ForwardBillingRetryAfter(exception);
        return Problem(
            detail: exception.Detail,
            statusCode: (int)exception.StatusCode,
            title: exception.Title,
            extensions: new Dictionary<string, object?>
            {
                ["billingTraceId"] = exception.TraceId,
                ["billingState"] = exception.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable ? "unavailable" : null,
                ["code"] = exception.Code,
                ["error"] = exception.Detail
            });
    }

    protected ObjectResult KanbanProblem(KanbanOperationException exception)
    {
        var statusCode = exception.Code is KanbanOperationException.ColumnNotEmpty or KanbanOperationException.TaskMoveConflict
            ? StatusCodes.Status409Conflict
            : StatusCodes.Status400BadRequest;
        var problem = new ProblemDetails
        {
            Detail = exception.Message,
            Status = statusCode,
            Title = statusCode == StatusCodes.Status409Conflict
                ? "Kanban operation conflicts with current data."
                : "Kanban operation could not be completed.",
            Type = $"https://httpstatuses.com/{statusCode}"
        };
        problem.Extensions["code"] = exception.Code;
        problem.Extensions["traceId"] = SafeTelemetry.TraceId(HttpContext);
        return StatusCode(statusCode, problem);
    }
}
