using KanbanTasker.DataAccess.Mcp;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Authentication;

public sealed class McpAuthorizationRevocation(
    IOpenIddictTokenManager tokens,
    IOpenIddictAuthorizationManager authorizations,
    McpGrantRevocationStore grants)
{
    public async Task RevokeAsync(string authorizationId, CancellationToken cancellationToken)
    {
        // Persist the application deny first. It remains authoritative even if a
        // successor token is created after the token-manager scan or cleanup fails.
        await grants.RevokeAsync(authorizationId, cancellationToken);
        var authorization = await authorizations.FindByIdAsync(authorizationId, cancellationToken);
        if (authorization is not null)
        {
            await authorizations.TryRevokeAsync(authorization, cancellationToken);
        }

        await tokens.RevokeByAuthorizationIdAsync(authorizationId, cancellationToken);
    }
}
