using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Apis.Auth;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace KanbanTasker.Api.Auth;

public sealed class GoogleSignInService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<GoogleSignInOptions> options,
    IHttpClientFactory httpClientFactory,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider,
    ILogger<GoogleSignInService> logger)
{
    public const string Provider = "google";
    public const string CanonicalIssuer = "https://accounts.google.com";
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private readonly IDataProtector brokerStateProtector =
        dataProtectionProvider.CreateProtector("KanbanTasker.Auth.GoogleBrokerState.v1");

    public async Task<string> CreateBrokerAuthorizeUrlAsync(
        string returnUrl,
        string clientKind,
        string purpose = GoogleAuthPurposes.Login,
        int? userProfileId = null,
        string? sessionKey = null,
        int? targetIdentityId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var configured = options.Value;
        if (string.IsNullOrWhiteSpace(configured.ServerClientSecret) || string.IsNullOrWhiteSpace(configured.CallbackUrl))
        {
            throw new InvalidOperationException("Google browser sign-in is not configured for this environment.");
        }
        var safeReturnUrl = NormalizeReturnUrl(returnUrl, clientKind, configured);
        var verifier = CreateRandomToken();
        var nonce = CreateRandomToken();
        var statePayload = brokerStateProtector.Protect(JsonSerializer.Serialize(new BrokerState(verifier, nonce)));
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        int? userSessionId = null;
        if (purpose != GoogleAuthPurposes.Login)
        {
            if (userProfileId is not > 0 || string.IsNullOrWhiteSpace(sessionKey))
            {
                throw new UnauthorizedAccessException("An active Kanban session is required for this Google operation.");
            }

            var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
                item => item.UserProfileId == userProfileId && item.SessionKey == sessionKey,
                cancellationToken) ?? throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
            if (session.RevokedAt != null || session.ExpiresAt <= now)
            {
                throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
            }
            userSessionId = session.Id;
            if (purpose == GoogleAuthPurposes.IdentityReauthorization)
            {
                var targetExists = targetIdentityId is > 0 && await db.UserIdentities.AsNoTracking().AnyAsync(
                    item => item.Id == targetIdentityId && item.UserProfileId == userProfileId,
                    cancellationToken);
                if (!targetExists)
                {
                    throw new KeyNotFoundException("Sign-in method was not found.");
                }
            }
        }

        db.AuthStates.Add(new AuthStateEntity
        {
            StateHash = KanbanAuthService.HashSecret(statePayload),
            Provider = Provider,
            Purpose = purpose,
            ReturnUrl = safeReturnUrl,
            ClientKind = NormalizeClientKind(clientKind),
            NonceHash = KanbanAuthService.HashSecret(nonce),
            UserProfileId = userProfileId,
            UserSessionId = userSessionId,
            TargetUserIdentityId = targetIdentityId,
            CreatedAt = now,
            ExpiresAt = now.Add(ChallengeLifetime)
        });
        await db.SaveChangesAsync(cancellationToken);

        var query = new Dictionary<string, string?>
        {
            ["client_id"] = configured.ServerClientId,
            ["redirect_uri"] = configured.CallbackUrl,
            ["response_type"] = "code",
            ["scope"] = "openid email profile",
            ["state"] = statePayload,
            ["nonce"] = nonce,
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account"
        };
        return QueryHelpers.AddQueryString("https://accounts.google.com/o/oauth2/v2/auth", query);
    }

    public async Task<(VerifiedProviderIdentity Identity, AuthStateEntity State)> HandleBrokerCallbackAsync(
        string code,
        string state,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        BrokerState protectedState;
        try
        {
            protectedState = JsonSerializer.Deserialize<BrokerState>(brokerStateProtector.Unprotect(state))
                ?? throw new SecurityTokenException("Google authorization state is invalid.");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new SecurityTokenException("Google authorization state is invalid.", ex);
        }

        var stored = await ConsumeBrokerStateAsync(state, cancellationToken);
        var idToken = await ExchangeAuthorizationCodeAsync(
            code,
            cancellationToken,
            options.Value.CallbackUrl,
            protectedState.CodeVerifier);
        return (await ValidateIdTokenAsync(
            idToken,
            stored.NonceHash,
            requireNonce: true,
            cancellationToken: cancellationToken), stored);
    }

    public Task<GoogleChallengeDto> CreateLoginChallengeAsync(
        string clientKind,
        CancellationToken cancellationToken = default) =>
        CreateChallengeAsync(GoogleAuthPurposes.Login, clientKind, null, null, null, cancellationToken);

    public Task<GoogleChallengeDto> CreateLinkChallengeAsync(
        int userProfileId,
        string sessionKey,
        string clientKind,
        CancellationToken cancellationToken = default) =>
        CreateChallengeAsync(GoogleAuthPurposes.Link, clientKind, userProfileId, sessionKey, null, cancellationToken);

    public Task<GoogleChallengeDto> CreateIdentityReauthorizationChallengeAsync(
        int userProfileId,
        string sessionKey,
        int targetIdentityId,
        string clientKind,
        CancellationToken cancellationToken = default) =>
        CreateChallengeAsync(
            GoogleAuthPurposes.IdentityReauthorization,
            clientKind,
            userProfileId,
            sessionKey,
            targetIdentityId,
            cancellationToken);

    public async Task<(VerifiedProviderIdentity Identity, AuthStateEntity Challenge)> ConsumeCredentialAsync(
        GoogleCredentialDto credential,
        string expectedPurpose,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        ValidateCredentialShape(credential);
        var challenge = await ConsumeChallengeAsync(credential.ChallengeHandle, expectedPurpose, cancellationToken);
        if (!string.Equals(challenge.ClientKind, NormalizeClientKind(credential.ClientKind), StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Google sign-in challenge belongs to a different client.");
        }
        var hasDirectIdToken = !string.IsNullOrWhiteSpace(credential.IdToken);
        var idToken = hasDirectIdToken
            ? credential.IdToken!
            : await ExchangeAuthorizationCodeAsync(credential.AuthorizationCode!, cancellationToken);
        return (await ValidateIdTokenAsync(idToken, challenge.NonceHash, hasDirectIdToken, cancellationToken), challenge);
    }

    private async Task<GoogleChallengeDto> CreateChallengeAsync(
        string purpose,
        string clientKind,
        int? userProfileId,
        string? sessionKey,
        int? targetIdentityId,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        int? userSessionId = null;
        if (purpose != GoogleAuthPurposes.Login)
        {
            if (userProfileId is not > 0 || string.IsNullOrWhiteSpace(sessionKey))
            {
                throw new UnauthorizedAccessException("An active Kanban session is required for this Google operation.");
            }

            var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
                item => item.UserProfileId == userProfileId && item.SessionKey == sessionKey,
                cancellationToken);
            if (session == null || session.RevokedAt != null || session.ExpiresAt <= now)
            {
                throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
            }

            userSessionId = session.Id;
            if (purpose == GoogleAuthPurposes.IdentityReauthorization)
            {
                var targetExists = targetIdentityId is > 0 && await db.UserIdentities.AsNoTracking().AnyAsync(
                    item => item.Id == targetIdentityId && item.UserProfileId == userProfileId,
                    cancellationToken);
                if (!targetExists)
                {
                    throw new KeyNotFoundException("Sign-in method was not found.");
                }
            }
        }

        var handle = CreateRandomToken();
        var nonce = CreateRandomToken();
        var expiresAt = now.Add(ChallengeLifetime);
        db.AuthStates.Add(new AuthStateEntity
        {
            StateHash = KanbanAuthService.HashSecret(handle),
            Provider = Provider,
            Purpose = purpose,
            ReturnUrl = string.Empty,
            ClientKind = NormalizeClientKind(clientKind),
            NonceHash = KanbanAuthService.HashSecret(nonce),
            UserProfileId = userProfileId,
            UserSessionId = userSessionId,
            TargetUserIdentityId = targetIdentityId,
            CreatedAt = now,
            ExpiresAt = expiresAt
        });
        await db.SaveChangesAsync(cancellationToken);
        return new GoogleChallengeDto { Handle = handle, Nonce = nonce, Purpose = purpose, ExpiresAt = expiresAt };
    }

    private async Task<AuthStateEntity> ConsumeChallengeAsync(
        string handle,
        string expectedPurpose,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(handle))
        {
            throw new UnauthorizedAccessException("Google sign-in challenge is required.");
        }

        var now = timeProvider.GetUtcNow();
        var hash = KanbanAuthService.HashSecret(handle);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var challenge = await db.AuthStates.AsNoTracking().SingleOrDefaultAsync(
            item => item.StateHash == hash && item.Provider == Provider,
            cancellationToken);
        if (challenge == null || challenge.ConsumedAt != null || challenge.ExpiresAt <= now ||
            !string.Equals(challenge.Purpose, expectedPurpose, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Google sign-in challenge expired.");
        }

        if (challenge.UserSessionId is > 0)
        {
            var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == challenge.UserSessionId &&
                        item.UserProfileId == challenge.UserProfileId,
                cancellationToken);
            if (session == null || session.RevokedAt != null || session.ExpiresAt <= now)
            {
                throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
            }
        }

        var claimed = await db.AuthStates
            .Where(item => item.Id == challenge.Id && item.ConsumedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ConsumedAt, now), cancellationToken);
        if (claimed != 1)
        {
            throw new UnauthorizedAccessException("Google sign-in challenge expired.");
        }

        challenge.ConsumedAt = now;
        return challenge;
    }

    private async Task<VerifiedProviderIdentity> ValidateIdTokenAsync(
        string idToken,
        string expectedNonceHash,
        bool requireNonce,
        CancellationToken cancellationToken)
    {
        try
        {
            var configured = options.Value;
            var payload = await GoogleJsonWebSignature.ValidateAsync(idToken, new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = [configured.ServerClientId],
                IssuedAtClockTolerance = TimeSpan.FromMinutes(2),
                ExpirationTimeClockTolerance = TimeSpan.FromMinutes(2)
            });
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsGoogleIssuer(payload.Issuer) || string.IsNullOrWhiteSpace(payload.Subject))
            {
                LogCredentialValidationFailure("issuer_or_subject_invalid");
                throw new SecurityTokenException("Google identity token issuer or subject is invalid.");
            }

            if (!payload.EmailVerified || string.IsNullOrWhiteSpace(payload.Email))
            {
                LogCredentialValidationFailure("email_unverified");
                throw new SecurityTokenException("Google identity email is not verified.");
            }

            if (requireNonce && !FixedTimeEquals(KanbanAuthService.HashSecret(payload.Nonce ?? string.Empty), expectedNonceHash))
            {
                LogCredentialValidationFailure("nonce_invalid");
                throw new SecurityTokenException("Google identity nonce is invalid.");
            }

            ValidateAuthorizedParty(idToken, configured);
            return new VerifiedProviderIdentity(
                Provider,
                CanonicalIssuer,
                payload.Subject,
                string.Empty,
                payload.Email,
                true,
                string.IsNullOrWhiteSpace(payload.Name) ? payload.Email : payload.Name);
        }
        catch (InvalidJwtException exception)
        {
            LogCredentialValidationFailure("jwt_invalid");
            throw new SecurityTokenException("Google identity token is invalid.", exception);
        }
    }

    private async Task<string> ExchangeAuthorizationCodeAsync(
        string code,
        CancellationToken cancellationToken,
        string? redirectUri = null,
        string? codeVerifier = null)
    {
        var configured = options.Value;
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(configured.ServerClientSecret))
        {
            throw new UnauthorizedAccessException("Google authorization code exchange is unavailable.");
        }

        var values = new Dictionary<string, string>
        {
            ["client_id"] = configured.ServerClientId,
            ["client_secret"] = configured.ServerClientSecret,
            ["code"] = code,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrWhiteSpace(redirectUri)) values["redirect_uri"] = redirectUri;
        if (!string.IsNullOrWhiteSpace(codeVerifier)) values["code_verifier"] = codeVerifier;
        using var content = new FormUrlEncodedContent(values);
        using var response = await httpClientFactory.CreateClient().PostAsync(
            "https://oauth2.googleapis.com/token",
            content,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new SecurityTokenException("Google authorization code could not be verified.");
        }

        var payload = await response.Content.ReadFromJsonAsync<GoogleTokenResponse>(cancellationToken);
        return string.IsNullOrWhiteSpace(payload?.IdToken)
            ? throw new SecurityTokenException("Google authorization code did not return an identity token.")
            : payload.IdToken;
    }

    private static void ValidateCredentialShape(GoogleCredentialDto credential)
    {
        var hasToken = !string.IsNullOrWhiteSpace(credential.IdToken);
        var hasCode = !string.IsNullOrWhiteSpace(credential.AuthorizationCode);
        if (hasToken == hasCode)
        {
            throw new UnauthorizedAccessException("Exactly one Google credential is required.");
        }
    }

    private void ValidateAuthorizedParty(string token, GoogleSignInOptions configured)
    {
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var authorizedParty = jwt.Claims.FirstOrDefault(claim => claim.Type == "azp")?.Value;
        if (string.IsNullOrWhiteSpace(authorizedParty))
        {
            return;
        }

        var allowed = configured.AllowedAuthorizedPartyClientIds
            .Append(configured.ServerClientId)
            .Where(value => !string.IsNullOrWhiteSpace(value));
        if (!allowed.Contains(authorizedParty, StringComparer.Ordinal))
        {
            LogCredentialValidationFailure("authorized_party_invalid");
            throw new SecurityTokenException("Google identity authorized party is invalid.");
        }
    }

    private void LogCredentialValidationFailure(string reason) =>
        logger.LogWarning(
            "Google credential validation failed. Reason={Reason}. No credential or identity claims were logged.",
            reason);

    private void EnsureConfigured()
    {
        var configured = options.Value;
        if (!configured.Enabled || string.IsNullOrWhiteSpace(configured.ServerClientId))
        {
            throw new GoogleSignInUnavailableException();
        }
    }

    public async Task<AuthStateEntity> ConsumeBrokerStateAsync(string state, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var hash = KanbanAuthService.HashSecret(state);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var stored = await db.AuthStates.AsNoTracking().SingleOrDefaultAsync(
            item => item.StateHash == hash && item.Provider == Provider,
            cancellationToken);
        if (stored == null || stored.ConsumedAt != null || stored.ExpiresAt <= now)
        {
            throw new UnauthorizedAccessException("Google authorization state expired.");
        }
        var claimed = await db.AuthStates
            .Where(item => item.Id == stored.Id && item.ConsumedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ConsumedAt, now), cancellationToken);
        if (claimed != 1) throw new UnauthorizedAccessException("Google authorization state expired.");
        stored.ConsumedAt = now;
        return stored;
    }

    private static string NormalizeReturnUrl(string returnUrl, string clientKind, GoogleSignInOptions configured)
    {
        var candidate = string.IsNullOrWhiteSpace(returnUrl)
            ? configured.DefaultReactReturnUrl
            : returnUrl.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            !configured.AllowedReturnUrls.Any(allowed =>
                Uri.TryCreate(allowed, UriKind.Absolute, out var allowedUri) &&
                string.Equals(uri.Scheme, allowedUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Host, allowedUri.Host, StringComparison.OrdinalIgnoreCase) &&
                uri.Port == allowedUri.Port &&
                string.Equals(uri.AbsolutePath, allowedUri.AbsolutePath, StringComparison.Ordinal) &&
                (string.Equals(uri.Query, allowedUri.Query, StringComparison.Ordinal) ||
                 IsWinUiAttemptQuery(uri, allowedUri, clientKind)) &&
                string.Equals(uri.Fragment, allowedUri.Fragment, StringComparison.Ordinal) &&
                string.IsNullOrEmpty(uri.UserInfo)))
        {
            throw new UnauthorizedAccessException("Google return URL is not allowed.");
        }
        return candidate;
    }

    private static bool IsWinUiAttemptQuery(Uri uri, Uri allowedUri, string clientKind)
    {
        // Only the already-allowlisted native callback may add one bounded correlation value.
        // This is not an OAuth redirect change or a general relaxation for web return URLs.
        const string prefix = "?authAttempt=";
        return clientKind == AuthClientKinds.WinUi
            && uri.Scheme is PackageDefaults.Scheme or PackageDefaults.Staging
            && uri.Host == "auth" && uri.AbsolutePath == "/google"
            && string.IsNullOrEmpty(allowedUri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && uri.Query.StartsWith(prefix, StringComparison.Ordinal)
            && uri.Query.Length == prefix.Length + 32
            && uri.Query[prefix.Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static bool IsGoogleIssuer(string issuer) =>
        issuer is "accounts.google.com" or CanonicalIssuer;

    private static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    private static string CreateRandomToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    private static string NormalizeClientKind(string clientKind) =>
        string.IsNullOrWhiteSpace(clientKind) ? "unknown" : clientKind.Trim()[..Math.Min(clientKind.Trim().Length, 40)];

    private sealed class GoogleTokenResponse
    {
        [JsonPropertyName("id_token")]
        public string IdToken { get; init; } = string.Empty;
    }

    private sealed record BrokerState(string CodeVerifier, string Nonce);
}
