using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;

namespace KanbanTasker.Api.Mcp.Admission;

public sealed class McpToolAdmission(
    IHttpContextAccessor httpAccessor,
    DelegatedAuthorizationService authorization,
    IRequestRateLimiter limiter,
    RequestRateLimitPolicies policies,
    McpWorkSlots slots) : IDelegatedToolAdmission
{
    public async Task<IDelegatedToolLease> AcquireAsync(DelegatedExecutionContext context, string tool, CancellationToken cancellationToken)
    {
        var mutation = tool switch
        {
            "create_task" or "update_task" or "complete_task" or "move_task" => true,
            "tools/list" or "list_workspaces" or "list_boards" or "get_board" or "search_tasks" or "get_task" or "get_operation_status" => false,
            _ => throw new DelegatedAccessDeniedException()
        };
        await authorization.AuthorizeConnectionAsync(context, cancellationToken);
        var http = httpAccessor.HttpContext ?? throw new DelegatedAccessDeniedException();
        var decision = await limiter.AcquireAsync(new RateLimitRequest(
            mutation ? McpAdmissionRules.Mutations : McpAdmissionRules.Reads,
            policies.Global(http).CallerDigest), cancellationToken);
        if (decision.Outcome != RateLimitOutcome.Granted)
        {
            throw new DelegatedCapacityException(
                decision.Outcome == RateLimitOutcome.Unavailable
                    ? DelegatedCapacityKind.DependencyUnavailable
                    : DelegatedCapacityKind.RateLimit,
                decision.RetryAfter);
        }

        return await slots.TryAcquireAsync(context.UserProfileId, mutation, cancellationToken)
            ?? throw new DelegatedCapacityException(false);
    }
}
