using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using KanbanTasker.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Diagnostics;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Mapping;

namespace KanbanTasker.Mcp.Registration;

public static class McpServiceCollectionExtensions
{
    /// <summary>
    /// Registers the currently implemented adapters. The API must supply authenticated
    /// request context, tool policies and admission before mapping any endpoint.
    /// </summary>
    public static IMcpServerBuilder AddKanbanMcpTools(this IServiceCollection services,
        bool enableInitializeCompatibility = true)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 16,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        // The SDK negotiates both wire formats by default. Compatibility never enables
        // persistent sessions: each request uses the host's fresh delegated context.
        return services.AddMcpServer(options =>
            options.ProtocolVersion = enableInitializeCompatibility ? null : "2026-07-28")
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithRequestFilters(filters => filters.AddListToolsFilter(next => async (request, cancellationToken) =>
            {
                var catalog = await McpCatalogAdmission.ExecuteAsync(request.Services,
                    token => next(request, token), cancellationToken);

                return McpOutputSchemas.IncludeErrors(catalog);
            }))
            .WithRequestFilters(filters => filters.AddCallToolFilter(next => (request, cancellationToken) =>
            {
                DelegatedExecutionContext? authority = null;

                return McpToolExecution.ExecuteAsync(
                    async () =>
                    {
                        var services = request.Services ?? throw new DelegatedAccessDeniedException();
                        authority = services.GetRequiredService<IDelegatedExecutionContextAccessor>().GetRequiredContext();
                        var admission = services.GetRequiredService<IDelegatedToolAdmission>();
                        await using var lease = await admission.AcquireAsync(authority, request.Params!.Name, cancellationToken);

                        return await next(request, lease.CancellationToken);
                    },
                    request.Params?.Name is "create_task" or "update_task" or "complete_task" or "move_task",
                    () => authority,
                    request.Services?.GetService<IMcpToolDiagnostics>(),
                    request.Params?.Name,
                    cancellationToken);
            }))
            .AddAuthorizationFilters()
            .WithTools<BoardTools>(json)
            .WithTools<WorkspaceTools>(json)
            .WithTools<TaskReadTools>(json)
            .WithTools<TaskWriteTools>(json)
            .WithTools<OperationStatusTools>(json);
    }
}
