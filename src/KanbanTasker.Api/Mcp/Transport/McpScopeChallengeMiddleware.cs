using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Api.Mcp.Authorization;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Transport;

/// <summary>Challenges before the SDK starts SSE; SDK/application execution authorization stays intact.</summary>
public sealed class McpScopeChallengeMiddleware(RequestDelegate next, IOptionsMonitor<McpOptions> options)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null ||
            !HttpMethods.IsPost(http.Request.Method) || http.Response.HasStarted || http.Features.Get<McpRequestIdentity>() is not { } identity)
        {
            await next(http);
            return;
        }

        var request = await McpWriteScopeRequest.ReadAsync(http.Request,
            options.CurrentValue.EnableInitializeCompatibility, http.RequestAborted);
        var challenge = request is null ? null : await http.RequestServices.GetRequiredService<McpScopeUpgradePolicy>().ChallengeAsync(
            identity.Context, request.Scope, request.WorkspaceId, http.RequestAborted);
        if (challenge is null)
        {
            await next(http);
            return;
        }

        http.RequestAborted.ThrowIfCancellationRequested();
        // All values come from fixed scopes and validated canonical configuration, never request text.
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", scope=\"{challenge.Scopes}\", resource_metadata=\"{challenge.ResourceMetadata}\"";
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
    }
}
