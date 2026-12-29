using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>
/// Keeps framework redemption for authorization codes, but rejects concurrent refresh
/// redemption instead of inheriting the framework's intentionally permissive refresh behavior.
/// </summary>
public sealed class McpTokenRedemptionHandler(
    IOpenIddictTokenManager tokens,
    McpAuthorizationRevocation revocation)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (context.EndpointType != OpenIddictServerEndpointType.Token || !context.Request.IsRefreshTokenGrantType())
        {
            await new OpenIddictServerHandlers.RedeemTokenEntry(tokens).HandleAsync(context);
            return;
        }

        var authentication = context.Transaction.GetProperty<OpenIddictServerEvents.ProcessAuthenticationContext>(
            typeof(OpenIddictServerEvents.ProcessAuthenticationContext).FullName!);
        var principal = authentication?.RefreshTokenPrincipal;
        var tokenId = principal?.GetTokenId();
        var authorizationId = principal?.GetAuthorizationId();
        if (string.IsNullOrWhiteSpace(tokenId) || string.IsNullOrWhiteSpace(authorizationId))
        {
            Reject(context);
            return;
        }

        var token = await tokens.FindByIdAsync(tokenId, context.CancellationToken);
        if (token is null)
        {
            Reject(context);
            return;
        }

        if (await tokens.TryRedeemAsync(token, context.CancellationToken))
        {
            return;
        }

        // The durable grant deny also covers a winner that creates its successor after
        // this request scans token entries. No first-party session/key is involved.
        await revocation.RevokeAsync(authorizationId, context.CancellationToken);
        Reject(context);
    }

    private static void Reject(OpenIddictServerEvents.ProcessSignInContext context)
    {
        context.Reject(OpenIddictConstants.Errors.InvalidGrant,
            "The refresh credential cannot be reused. Reconnect to continue.");
    }
}
