using KanbanTasker.Application.DelegatedAccess;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed record McpToolScopeRequirement(string Scope) : IAuthorizationRequirement;

public sealed class McpToolScopeHandler(
    IDelegatedExecutionContextAccessor contextAccessor,
    IServiceProvider services,
    IHttpContextAccessor httpContextAccessor,
    IOptionsMonitor<McpOptions> options) : AuthorizationHandler<McpToolScopeRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        McpToolScopeRequirement requirement)
    {
        var settings = options.CurrentValue;
        if (!IsEnabled(settings, requirement.Scope))
        {
            context.Fail();
            return;
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None);
            if (requirement.Scope != DelegatedScopes.Read) deadline.CancelAfter(TimeSpan.FromSeconds(2));
            var delegated = contextAccessor.GetRequiredContext();
            var authorization = services.GetRequiredService<DelegatedAuthorizationService>();
            var grant = await authorization.AuthorizeAsync(
                delegated, requirement.Scope, workspaceId: null,
                deadline.Token);

            if (requirement.Scope != DelegatedScopes.Read && !grant.WritesEnabled)
            {
                context.Fail();
                return;
            }

            context.Succeed(requirement);
        }
        catch (UnauthorizedAccessException)
        {
            if (await CanDiscoverAsync(context, requirement.Scope))
            {
                context.Succeed(requirement);
                return;
            }
            context.Fail();
        }
    }

    private Task<bool> CanDiscoverAsync(AuthorizationHandlerContext context, string scope) =>
        context.Resource is RequestContext<ListToolsRequestParams> && scope != DelegatedScopes.Read
            ? services.GetRequiredService<McpScopeUpgradePolicy>().CanDiscoverAsync(contextAccessor.GetRequiredContext(), scope,
                httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None)
            : Task.FromResult(false);

    private static bool IsEnabled(McpOptions settings, string scope) =>
        settings.Enabled && settings.OAuthEnabled && (scope == DelegatedScopes.Read ||
            settings.EnabledWriteScopes.Contains(scope, StringComparer.Ordinal));
}
