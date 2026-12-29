using KanbanTasker.Application.DelegatedAccess;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed record McpRecoveryScopeRequirement : IAuthorizationRequirement;

public sealed class McpRecoveryScopeHandler(
    IDelegatedExecutionContextAccessor contextAccessor,
    IServiceProvider services,
    IHttpContextAccessor httpContextAccessor,
    IOptionsMonitor<McpOptions> options) : AuthorizationHandler<McpRecoveryScopeRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, McpRecoveryScopeRequirement requirement)
    {
        if (!options.CurrentValue.Enabled || !options.CurrentValue.OAuthEnabled)
        {
            context.Fail();
            return;
        }

        try
        {
            var delegated = contextAccessor.GetRequiredContext();
            var authorization = services.GetRequiredService<DelegatedAuthorizationService>();
            var grant = await authorization.AuthorizeConnectionAsync(delegated,
                httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None);
            if (delegated.Scopes.Any(scope => scope != DelegatedScopes.Read &&
                DelegatedScopes.All.Contains(scope) && grant.Scopes.Contains(scope)))
            {
                context.Succeed(requirement);
            }
        }
        catch (UnauthorizedAccessException)
        {
            context.Fail();
        }
    }
}
