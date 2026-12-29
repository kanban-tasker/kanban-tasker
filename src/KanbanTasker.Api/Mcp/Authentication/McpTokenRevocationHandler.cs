using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Disconnects the linked grant only after framework token and client validation.</summary>
public sealed class McpTokenRevocationHandler(
    McpAuthorizationRevocation revocation,
    IOptionsMonitor<McpOptions> options)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleRevocationRequestContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleRevocationRequestContext context)
    {
        var principal = context.GenericTokenPrincipal;
        if (principal is null || string.IsNullOrWhiteSpace(principal.GetAuthorizationId()) ||
            principal.GetPresenters() is not [var clientId] || clientId != context.Request.ClientId ||
            !HasBoundResource(principal))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidToken);
            return;
        }

        // Losing workspace eligibility must not prevent a client from removing its own
        // authority. No workspace membership or Billing admission is required here.
        await revocation.RevokeAsync(principal.GetAuthorizationId()!, context.CancellationToken);
    }

    private bool HasBoundResource(System.Security.Claims.ClaimsPrincipal principal)
    {
        // Access tokens carry the resource as audience; refresh credentials retain
        // the framework's private resource claim. Both require the exact module resource.
        var resources = principal.HasTokenType(OpenIddictConstants.TokenTypeIdentifiers.AccessToken)
            ? principal.GetAudiences()
            : principal.GetResources();

        return resources is [var resource] && resource == options.CurrentValue.Resource;
    }
}
