using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Revokes persistent grant authority as well as the framework's token family.</summary>
public sealed class McpRefreshReplayHandler(
    IOpenIddictTokenManager tokens,
    McpAuthorizationRevocation revocation)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateTokenContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateTokenContext context)
    {
        // Ordered after cryptographic/proof validation and before entry-status handling.
        if (context.Principal?.HasTokenType(OpenIddictConstants.TokenTypeIdentifiers.RefreshToken) != true ||
            string.IsNullOrWhiteSpace(context.TokenId) || string.IsNullOrWhiteSpace(context.AuthorizationId))
        {
            return;
        }

        var token = await tokens.FindByIdAsync(context.TokenId, context.CancellationToken);
        if (token is null || !await tokens.HasStatusAsync(token, OpenIddictConstants.Statuses.Redeemed, context.CancellationToken))
        {
            return;
        }

        await revocation.RevokeAsync(context.AuthorizationId, context.CancellationToken);
        context.Reject(OpenIddictConstants.Errors.InvalidToken,
            "The refresh credential cannot be reused. Reconnect to continue.");
    }
}
