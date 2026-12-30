using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.Auth;

public sealed partial class AppleSignInService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<AppleSignInOptions> options,
    IHttpClientFactory httpClientFactory,
    IConfigurationManager<OpenIdConnectConfiguration> appleConfiguration,
    TimeProvider timeProvider,
    ILogger<AppleSignInService> logger) : IDurableAppleTokenRevocationService
{
    private const string Provider = "apple";
    private const string AppleIssuer = "https://appleid.apple.com";

    public async Task<string> CreateAuthorizeUrlAsync(
        string returnUrl,
        string clientKind,
        int? userProfileId,
        CancellationToken cancellationToken = default,
        bool isMcpLogin = false) =>
        await CreateAuthorizeUrlAsync(
            returnUrl,
            clientKind,
            userProfileId,
            userProfileId is > 0 ? "link" : "login",
            sessionKey: null,
            targetUserIdentityId: null,
            cancellationToken,
            isMcpLogin);

    public async Task<string> CreateDeletionReauthorizationUrlAsync(
        string returnUrl,
        string clientKind,
        int userProfileId,
        string sessionKey,
        CancellationToken cancellationToken = default) =>
        await CreateAuthorizeUrlAsync(
            returnUrl,
            clientKind,
            userProfileId,
            "reauthorize_delete",
            sessionKey,
            targetUserIdentityId: null,
            cancellationToken);

    public async Task<string> CreateLinkAuthorizeUrlAsync(
        string returnUrl,
        string clientKind,
        int userProfileId,
        string sessionKey,
        CancellationToken cancellationToken = default) =>
        await CreateAuthorizeUrlAsync(
            returnUrl,
            clientKind,
            userProfileId,
            "link",
            sessionKey,
            targetUserIdentityId: null,
            cancellationToken);

    public async Task<string> CreateIdentityUnlinkReauthorizationUrlAsync(
        string returnUrl,
        string clientKind,
        int userProfileId,
        string sessionKey,
        int targetUserIdentityId,
        CancellationToken cancellationToken = default) =>
        await CreateAuthorizeUrlAsync(
            returnUrl,
            clientKind,
            userProfileId,
            "reauthorize_unlink",
            sessionKey,
            targetUserIdentityId,
            cancellationToken);

    private async Task<string> CreateAuthorizeUrlAsync(
        string returnUrl,
        string clientKind,
        int? userProfileId,
        string purpose,
        string? sessionKey,
        int? targetUserIdentityId,
        CancellationToken cancellationToken,
        bool isMcpLogin = false)
    {
        var configured = options.Value;
        EnsureEnabled(configured);

        var state = CreateRandomToken();
        var nonce = CreateRandomToken();
        var nonceHash = KanbanAuthService.HashSecret(nonce);
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        int? userSessionId = null;
        if ((purpose is "link" or "reauthorize_delete" or "reauthorize_unlink") &&
            !string.IsNullOrWhiteSpace(sessionKey))
        {
            if (userProfileId is not > 0 || string.IsNullOrWhiteSpace(sessionKey))
            {
                throw new UnauthorizedAccessException("An active Kanban session is required for this Apple operation.");
            }

            var initiatingSession = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
                candidate => candidate.SessionKey == sessionKey && candidate.UserProfileId == userProfileId.Value,
                cancellationToken);
            if (initiatingSession == null ||
                initiatingSession.RevokedAt != null ||
                initiatingSession.ExpiresAt <= now)
            {
                throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
            }

            userSessionId = initiatingSession.Id;
            if (purpose.Equals("reauthorize_unlink", StringComparison.Ordinal))
            {
                var targetExists = targetUserIdentityId is > 0 && await db.UserIdentities.AsNoTracking().AnyAsync(
                    item => item.Id == targetUserIdentityId.Value && item.UserProfileId == userProfileId.Value,
                    cancellationToken);
                if (!targetExists)
                {
                    throw new KeyNotFoundException("Sign-in method was not found.");
                }
            }
        }

        db.AuthStates.Add(new AuthStateEntity
        {
            StateHash = KanbanAuthService.HashSecret(state),
            Provider = Provider,
            Purpose = purpose,
            ReturnUrl = NormalizeReturnUrl(returnUrl, configured, clientKind, purpose),
            ClientKind = string.IsNullOrWhiteSpace(clientKind) ? "web" : clientKind,
            IsMcpLogin = purpose == "login" && clientKind == "web" && isMcpLogin ? true : null,
            NonceHash = nonceHash,
            UserProfileId = userProfileId,
            UserSessionId = userSessionId,
            TargetUserIdentityId = targetUserIdentityId,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(10)
        });
        await db.SaveChangesAsync(cancellationToken);

        var query = new Dictionary<string, string?>
        {
            ["client_id"] = configured.ClientId,
            ["redirect_uri"] = configured.CallbackUrl,
            ["response_type"] = "code id_token",
            ["response_mode"] = "form_post",
            ["scope"] = "name email",
            ["state"] = state,
            ["nonce"] = nonce
        };
        return QueryHelpers.AddQueryString("https://appleid.apple.com/auth/authorize", query);
    }

    public async Task<(VerifiedProviderIdentity Identity, AuthStateEntity State, string AuthorizationCode)> HandleCallbackAsync(
        string code,
        string idToken,
        string state,
        CancellationToken cancellationToken = default)
    {
        var configured = options.Value;
        EnsureEnabled(configured);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var stateHash = KanbanAuthService.HashSecret(state);
        var now = timeProvider.GetUtcNow();
        var storedState = await db.AuthStates
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.StateHash == stateHash && item.Provider == Provider,
                cancellationToken);
        if (storedState == null ||
            storedState.ConsumedAt != null ||
            storedState.ExpiresAt <= now ||
            string.IsNullOrWhiteSpace(storedState.NonceHash) ||
            !IsSupportedPurpose(storedState.Purpose))
        {
            throw new UnauthorizedAccessException("Apple sign-in state expired.");
        }

        var claimed = await db.AuthStates
            .Where(item => item.Id == storedState.Id &&
                           item.Provider == Provider &&
                           item.Purpose == storedState.Purpose &&
                           item.ConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.ConsumedAt, now),
                cancellationToken);
        if (claimed != 1)
        {
            throw new UnauthorizedAccessException("Apple sign-in state expired.");
        }

        if ((storedState.Purpose.Equals("reauthorize_delete", StringComparison.OrdinalIgnoreCase) ||
             storedState.Purpose.Equals("reauthorize_unlink", StringComparison.OrdinalIgnoreCase)) &&
            (storedState.UserSessionId is not > 0 ||
             string.IsNullOrWhiteSpace(code) ||
             string.IsNullOrWhiteSpace(idToken)))
        {
            throw new UnauthorizedAccessException("Apple deletion reauthorization response was incomplete.");
        }

        var token = string.IsNullOrWhiteSpace(idToken)
            ? (await ExchangeCodeAsync(code, configured, CreateWebTokenClient(configured), cancellationToken)).IdToken
            : idToken;
        return (
            await ValidateIdentityTokenAsync(
                token,
                configured.ClientId,
                storedState.NonceHash,
                hashTokenNonce: true,
                cancellationToken: cancellationToken),
            storedState,
            code);
    }

    public async Task<AuthStateEntity?> TryGetStoredStateAsync(
        string state,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var stateHash = KanbanAuthService.HashSecret(state);
        return await db.AuthStates
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.StateHash == stateHash && item.Provider == Provider,
                cancellationToken);
    }

    public Task<VerifiedProviderIdentity> ValidateNativeTokenAsync(
        string identityToken,
        string nonce,
        CancellationToken cancellationToken = default)
    {
        var configured = options.Value;
        EnsureEnabled(configured);
        if (string.IsNullOrWhiteSpace(configured.BundleId))
        {
            throw new InvalidOperationException("Apple Sign-In bundle id is required for native token validation.");
        }

        if (string.IsNullOrWhiteSpace(nonce))
        {
            throw new UnauthorizedAccessException("Apple nonce is required.");
        }

        return ValidateIdentityTokenAsync(
            identityToken,
            configured.BundleId,
            HashNonce(nonce),
            hashTokenNonce: false,
            cancellationToken: cancellationToken);
    }

    public async Task<bool> RevokeAuthorizationCodeAsync(
        AppleTokenRevocationRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var token = await PrepareRevocationAsync(request, cancellationToken);
            return token is not null && await RevokePreparedTokenAsync(token, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or
                                      TaskCanceledException or
                                      UnauthorizedAccessException or
                                      SecurityTokenException)
        {
            logger.LogWarning(ex, "Apple token revocation failed during account deletion.");
            return false;
        }
    }

    private async Task<VerifiedProviderIdentity> ValidateIdentityTokenAsync(
        string identityToken,
        string expectedAudience,
        string? expectedNonce,
        bool hashTokenNonce,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(expectedAudience))
        {
            throw new InvalidOperationException("Apple token audience is not configured.");
        }

        var configuration = await appleConfiguration.GetConfigurationAsync(cancellationToken);
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = AppleIssuer,
            ValidateAudience = true,
            ValidAudience = expectedAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(3)
        };
        var principal = new JwtSecurityTokenHandler().ValidateToken(identityToken, parameters, out _);
        if (!string.IsNullOrWhiteSpace(expectedNonce))
        {
            var tokenNonce = principal.FindFirstValue("nonce") ?? string.Empty;
            var nonceToCompare = hashTokenNonce
                ? KanbanAuthService.HashSecret(tokenNonce)
                : tokenNonce;
            if (!FixedTimeEquals(nonceToCompare, expectedNonce))
            {
                throw new UnauthorizedAccessException("Apple nonce validation failed.");
            }
        }

        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                      principal.FindFirstValue("sub") ??
                      throw new UnauthorizedAccessException("Apple token does not include a stable subject.");
        var email = principal.FindFirstValue(ClaimTypes.Email) ??
                    principal.FindFirstValue("email") ??
                    string.Empty;
        var emailVerifiedClaim = principal.FindFirstValue("email_verified");
        var emailVerified = emailVerifiedClaim is "true" or "1" || bool.TryParse(emailVerifiedClaim, out var parsed) && parsed;

        return new VerifiedProviderIdentity(
            Provider,
            AppleIssuer,
            subject,
            string.Empty,
            email,
            emailVerified,
            email);
    }

    private async Task<AppleTokenResponse> ExchangeCodeAsync(
        string code,
        AppleSignInOptions configured,
        AppleTokenClient tokenClient,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new UnauthorizedAccessException("Apple authorization code is required.");
        }

        var form = new Dictionary<string, string>
        {
            ["client_id"] = tokenClient.ClientId,
            ["client_secret"] = CreateClientSecret(configured, tokenClient.ClientId),
            ["code"] = code,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrWhiteSpace(tokenClient.RedirectUri))
        {
            form["redirect_uri"] = tokenClient.RedirectUri;
        }

        using var content = new FormUrlEncodedContent(form);
        using var response = await httpClientFactory.CreateClient().PostAsync(
            "https://appleid.apple.com/auth/token",
            content,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<AppleTokenResponse>(cancellationToken);
        if (payload == null || string.IsNullOrWhiteSpace(payload.IdToken))
        {
            throw new UnauthorizedAccessException("Apple did not return an identity token.");
        }

        return payload;
    }

    private static AppleTokenClient CreateTokenClient(AppleSignInOptions configured, string? authorizationCodeClient)
    {
        var normalized = string.IsNullOrWhiteSpace(authorizationCodeClient)
            ? "web"
            : authorizationCodeClient.Trim().ToLowerInvariant();
        return normalized switch
        {
            "web" => CreateWebTokenClient(configured),
            "ios" => CreateIosTokenClient(configured),
            _ => throw new UnauthorizedAccessException($"Unsupported Apple authorization code client '{authorizationCodeClient}'.")
        };
    }

    private static AppleTokenClient CreateWebTokenClient(AppleSignInOptions configured)
    {
        EnsureEnabled(configured);
        return new AppleTokenClient(configured.ClientId, configured.CallbackUrl);
    }

    private static AppleTokenClient CreateIosTokenClient(AppleSignInOptions configured)
    {
        EnsurePrivateKeyConfigured(configured);
        if (string.IsNullOrWhiteSpace(configured.BundleId))
        {
            throw new InvalidOperationException("Apple Sign-In bundle id is required for iOS authorization-code revocation.");
        }

        return new AppleTokenClient(configured.BundleId, RedirectUri: null);
    }

    private static string CreateClientSecret(AppleSignInOptions configured, string subject)
    {
        EnsurePrivateKeyConfigured(configured);
        using var ecdsa = ECDsa.Create();
        var privateKey = configured.PrivateKey
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("-----BEGIN PRIVATE KEY-----", string.Empty, StringComparison.Ordinal)
            .Replace("-----END PRIVATE KEY-----", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Trim();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKey), out _);
        var key = new ECDsaSecurityKey(ecdsa)
        {
            KeyId = configured.KeyId,
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };
        var credentials = new SigningCredentials(key, SecurityAlgorithms.EcdsaSha256);
        var token = new JwtSecurityToken(
            issuer: configured.TeamId,
            audience: AppleIssuer,
            claims: [],
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);
        token.Header["kid"] = configured.KeyId;
        token.Payload["sub"] = subject;
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static void EnsureEnabled(AppleSignInOptions configured)
    {
        if (!configured.Enabled)
        {
            throw new InvalidOperationException("Apple Sign-In is not configured.");
        }

        if (string.IsNullOrWhiteSpace(configured.ClientId) || string.IsNullOrWhiteSpace(configured.CallbackUrl))
        {
            throw new InvalidOperationException("Apple Sign-In client id and callback URL are required.");
        }
    }

    private static void EnsurePrivateKeyConfigured(AppleSignInOptions configured)
    {
        if (!configured.Enabled)
        {
            throw new InvalidOperationException("Apple Sign-In is not configured.");
        }

        if (string.IsNullOrWhiteSpace(configured.TeamId) ||
            string.IsNullOrWhiteSpace(configured.KeyId) ||
            string.IsNullOrWhiteSpace(configured.PrivateKey))
        {
            throw new InvalidOperationException("Apple Sign-In team id, key id, and private key are required.");
        }
    }

    internal static string NormalizeReturnUrl(string returnUrl, AppleSignInOptions configured, string clientKind, string purpose)
    {
        if (configured.IndependentRegistration && clientKind == "android")
        {
            const string marker = "?state=";
            var index = returnUrl.IndexOf(marker, StringComparison.Ordinal);
            var login = purpose == "login";
            if (login && (index < 0 || returnUrl.Length - index - marker.Length != 43 ||
                !returnUrl[(index + marker.Length)..].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
                throw new InvalidOperationException("Android sign-in requires a unique return state.");
            var destination = login ? returnUrl[..index] : returnUrl;
            if (!configured.AllowedReturnUrls.Contains(destination, StringComparer.Ordinal) ||
                !Uri.TryCreate(destination, UriKind.Absolute, out var url) || url.Scheme != "https" ||
                url.AbsolutePath != "/mobile/callback" || url.UserInfo != "" || url.Query != "" || url.Fragment != "")
                throw new InvalidOperationException("Configure an exact Android HTTPS app link.");
            return returnUrl;
        }

        var fallback = configured.DefaultReactReturnUrl;
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return fallback;
        }

        var allowedEntries = configured.AllowedReturnUrls
            .Concat(configured.AllowedReturnUrlPrefixes)
            .Append(configured.DefaultReactReturnUrl)
            .Append(configured.WinUiReturnUrl);
        var allowed = ReturnUrlAllowlist.IsAllowed(
            returnUrl,
            allowedEntries,
            [
                PackageDefaults.Scheme + "://auth/apple",
                PackageDefaults.Scheme + "://auth/apple-link"
            ]);
        return allowed ? returnUrl : fallback;
    }

    private static string CreateRandomToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncoder.Encode(bytes.ToArray());
    }

    private static string HashNonce(string nonce) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)));

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static bool IsSupportedPurpose(string purpose) =>
        purpose is "login" or "link" or "reauthorize_delete" or "reauthorize_unlink";

    private sealed class AppleTokenResponse
    {
        [JsonPropertyName("id_token")]
        public string IdToken { get; set; } = string.Empty;

        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;
    }

    private sealed record AppleTokenClient(string ClientId, string? RedirectUri);
}
