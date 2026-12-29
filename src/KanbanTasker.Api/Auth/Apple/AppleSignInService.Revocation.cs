using KanbanTasker.Application.Account;

namespace KanbanTasker.Api.Auth;

public sealed partial class AppleSignInService
{
    public async Task<AppleRevocationToken?> PrepareRevocationAsync(
        AppleTokenRevocationRequest request, CancellationToken cancellationToken = default)
    {
        if (request.ExpectedIdentities.Count == 0 || request.ExpectedIdentities.Any(identity =>
                string.IsNullOrWhiteSpace(identity.Issuer) || string.IsNullOrWhiteSpace(identity.Subject)))
            throw new UnauthorizedAccessException("A linked Apple identity is required for token revocation.");

        var configured = options.Value;
        var client = CreateTokenClient(configured, request.AuthorizationCodeClient);
        var response = await ExchangeCodeAsync(request.AuthorizationCode, configured, client, cancellationToken);
        var identity = await ValidateIdentityTokenAsync(response.IdToken, client.ClientId,
            expectedNonce: null, hashTokenNonce: false, cancellationToken);
        if (!request.ExpectedIdentities.Any(expected => identity.Issuer.Equals(expected.Issuer, StringComparison.Ordinal)
                && identity.Subject.Equals(expected.Subject, StringComparison.Ordinal)))
            throw new UnauthorizedAccessException("Apple authorization code identity did not match the linked account.");

        var useRefreshToken = !string.IsNullOrWhiteSpace(response.RefreshToken);
        var token = useRefreshToken ? response.RefreshToken : response.AccessToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            logger.LogWarning("Apple authorization code exchange did not return a revocable token.");
            return null;
        }
        return new(token, useRefreshToken ? "refresh_token" : "access_token", client.ClientId);
    }

    public async Task<bool> RevokePreparedTokenAsync(AppleRevocationToken token, CancellationToken cancellationToken = default)
    {
        var configured = options.Value;
        if (string.IsNullOrWhiteSpace(token.Token) || token.Token.Length > 16000
            || token.TokenTypeHint is not ("refresh_token" or "access_token")
            || string.IsNullOrWhiteSpace(token.ClientId)
            || (token.ClientId != configured.ClientId && token.ClientId != configured.BundleId))
            throw new UnauthorizedAccessException("The stored Apple revocation material is not valid for this application.");

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = token.ClientId,
            ["client_secret"] = CreateClientSecret(configured, token.ClientId),
            ["token"] = token.Token,
            ["token_type_hint"] = token.TokenTypeHint
        });
        using var response = await httpClientFactory.CreateClient().PostAsync(
            "https://appleid.apple.com/auth/revoke", content, cancellationToken);
        if (response.IsSuccessStatusCode) return true;
        logger.LogWarning("Apple token revocation failed with status {StatusCode}.", (int)response.StatusCode);
        return false;
    }
}
