using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

public sealed class McpProtocolAdmissionHandler(
    IHttpContextAccessor httpContextAccessor,
    IOptionsMonitor<McpOptions> options) : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessRequestContext>
{
    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessRequestContext context)
    {
        if (context.EndpointType == OpenIddictServerEndpointType.Unknown)
        {
            return ValueTask.CompletedTask;
        }

        var http = httpContextAccessor.HttpContext;
        var admission = http?.Features.Get<McpProtocolAdmission>();
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled || admission is null ||
            admission.Path != http!.Request.Path.Value || admission.Method != http.Request.Method)
        {
            // Even an encoded/case-varied alias recognized by the framework must have
            // passed our exact route and admission policy before protocol handling.
            context.Reject(OpenIddictConstants.Errors.InvalidRequest,
                "This authorization endpoint is unavailable.");
        }

        return ValueTask.CompletedTask;
    }
}
