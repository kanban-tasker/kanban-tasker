using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authentication;

public static class McpResourceDiscovery
{
    public static IEndpointConventionBuilder MapMcpResourceDiscovery(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet(McpProtocolSurface.ResourceMetadata, Render).AllowAnonymous();
    }

    internal static IResult Render(HttpContext http, IOptionsMonitor<McpOptions> options)
    {
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled || http.Features.Get<McpProtocolAdmission>() is null)
        {
            return Results.NotFound();
        }

        return Results.Json(new
        {
            resource = settings.Resource,
            authorization_servers = new[] { settings.Issuer },
            scopes_supported = new[] { McpConnectionConsent.Scope },
            bearer_methods_supported = new[] { "header" }
        });
    }
}
