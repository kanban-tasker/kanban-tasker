using KanbanTasker.Api.Identity;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Api.Mcp.Authorization;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Kanban;
using KanbanTasker.DataAccess.Mcp;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Registration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using KanbanTasker.Api.Mcp.Admission;
using KanbanTasker.Mcp.Diagnostics;
using KanbanTasker.Api.Mcp.Diagnostics;
using KanbanTasker.Mcp.Contracts;
using KanbanTasker.Api.Mcp.Hosting;

namespace KanbanTasker.Api.Mcp;

public static class McpExecutionRegistration
{
    /// <summary>Called only by a host that has qualified dedicated authentication and admission.</summary>
    public static IServiceCollection AddMcpRequestExecution(this IServiceCollection services,
        bool enableInitializeCompatibility = true)
    {
        // PostgreSQL counter preparation must include optional module buckets before
        // admission; supplying a rule only at request time leaves it unprepared.
        foreach (var rule in McpAdmissionRules.All)
        {
            services.AddSingleton(rule);
        }

        services.TryAddSingleton<McpConcurrencyOptions>();
        services.TryAddSingleton<McpPeerAdmission>();
        services.TryAddScoped<McpTransportAdmission>();
        services.AddSingleton<McpWorkSlots>();
        services.AddSingleton<McpMutationBudget>();
        services.AddScoped<IDelegatedToolAdmission, McpToolAdmission>();
        services.AddScoped<IMcpToolDiagnostics, McpToolDiagnostics>();
        services.AddScoped<IMcpAppLinks, McpAppLinks>();

        services.AddScoped<McpGrantStateReader>();
        services.AddScoped<IDelegatedGrantReader, McpGrantReader>();
        services.AddScoped<IDelegatedEnvironmentPolicy, McpEnvironmentPolicy>();
        services.AddScoped<DelegatedAuthorizationService>();
        services.AddScoped<DelegatedCredentialAccess>();
        services.AddScoped<DelegatedConsentPolicy>();
        services.AddScoped<McpWorkspaceMembershipReader>();
        services.AddScoped<IDelegatedWorkspaceMembership, McpWorkspaceMembership>();
        services.AddScoped<IDelegatedExecutionContextAccessor, McpExecutionContextAccessor>();
        services.AddScoped<HttpCurrentUserAccessor>();
        services.AddScoped<ICurrentUserAccessor, McpCurrentUserAccessor>();
        services.AddScoped<IDelegatedBoardQueries, DelegatedBoardQueries>();
        services.AddScoped<IDelegatedWorkspaceQueries, DelegatedWorkspaceQueries>();
        services.AddScoped<McpTaskReader>();
        services.AddScoped<IDelegatedTaskReader, McpTaskQueriesAdapter>();
        services.AddScoped<IDelegatedTaskQueries, DelegatedTaskQueries>();
        services.AddScoped<IDelegatedTaskMutations>(provider =>
            (IDelegatedTaskMutations)provider.GetRequiredService<IWorkspaceKanbanService>());
        services.AddScoped<IDelegatedWriteAdmission, McpWriteAdmission>();
        services.AddScoped<DelegatedTaskWrites>();
        services.AddScoped<McpOperationStatusReader>();
        services.AddScoped<IDelegatedOperationStatusReader, McpOperationStatusAdapter>();
        services.AddScoped<DelegatedOperationRecovery>();
        services.AddScoped<DelegatedReadPaging>();
        services.AddSingleton<IDelegatedReadCursorCodec, McpReadCursorCodec>();
        services.AddScoped<IAuthorizationHandler, McpToolScopeHandler>();
        services.AddScoped<McpScopeUpgradePolicy>();
        services.AddScoped<IAuthorizationHandler, McpRecoveryScopeHandler>();

        services.AddAuthorization(options =>
        {
            AddPolicy(options, McpToolPolicies.Read, DelegatedScopes.Read);
            AddPolicy(options, McpToolPolicies.CreateTask, DelegatedScopes.CreateTask);
            AddPolicy(options, McpToolPolicies.UpdateTask, DelegatedScopes.UpdateTask);
            AddPolicy(options, McpToolPolicies.MoveTask, DelegatedScopes.MoveTask);
            options.AddPolicy(McpToolPolicies.Recovery, policy =>
            {
                policy.AddAuthenticationSchemes(McpAuthentication.Scheme);
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new McpRecoveryScopeRequirement());
            });
        });
        services.AddKanbanMcpTools(enableInitializeCompatibility);

        return services;
    }

    private static void AddPolicy(AuthorizationOptions options, string name, string scope)
    {
        options.AddPolicy(name, policy =>
        {
            policy.AddAuthenticationSchemes(McpAuthentication.Scheme);
            policy.RequireAuthenticatedUser();
            policy.AddRequirements(new McpToolScopeRequirement(scope));
        });
    }
}
