using System.Globalization;
using System.Security.Claims;
using Asp.Versioning;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth/browser")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class BrowserAuthController(
    BrowserSessionService sessions,
    BrowserSessionCookieService cookies,
    BrowserCsrfService csrf,
    KanbanAuthService authService,
    MicrosoftTokenValidator microsoftTokenValidator,
    GoogleSignInService googleSignInService,
    ILogger<BrowserAuthController> logger) : ControllerBase
{
    [Authorize(Policy = BrowserSessionAuthenticationHandler.AuthorizationPolicyName)]
    [HttpGet("session")]
    [BrowserSessionBootstrap]
    [AllowDuringAccountDeletion]
    public async Task<ActionResult<BrowserAuthSessionDto>> GetSession(CancellationToken cancellationToken)
    {
        return TryReadBrowserClaims(out var claims)
            ? Ok(await BuildResponseAsync(claims, cancellationToken))
            : Unauthorized(BrowserSessionInvalid());
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("microsoft/exchange")]
    public async Task<ActionResult<BrowserAuthSessionDto>> ExchangeMicrosoft(
        CancellationToken cancellationToken)
    {
        try
        {
            var identity = await microsoftTokenValidator.ValidateAsync(ReadBearerToken(), cancellationToken);
            var resolved = await authService.ResolveIdentityContextAsync(identity, "web", cancellationToken);
            return Ok(CreateResponse(await sessions.CreateAsync(
                resolved.User.Id,
                cancellationToken,
                resolved.UserIdentityId)));
        }
        catch (SecurityTokenException)
        {
            return Unauthorized(new { code = "microsoft_token_invalid", message = "Microsoft sign-in could not be verified." });
        }
        catch (EnvironmentAccessDeniedException)
        {
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { code = "microsoft_token_required", message = ex.Message });
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("session/exchange-code")]
    public async Task<ActionResult<BrowserAuthSessionDto>> ExchangeCode(
        AuthCodeExchangeRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(CreateResponse(await sessions.ExchangeLoginCodeAsync(request.Code, cancellationToken)));
        }
        catch (EnvironmentAccessDeniedException)
        {
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { code = "login_code_invalid", message = ex.Message });
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.SessionRefresh)]
    [HttpPost("session/migrate")]
    public async Task<ActionResult<BrowserAuthSessionDto>> Migrate(
        BrowserSessionMigrationRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(CreateResponse(await sessions.MigrateLegacyAsync(request.RefreshToken, cancellationToken)));
        }
        catch (EnvironmentAccessDeniedException)
        {
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { code = "session_expired", message = ex.Message });
        }
    }

    [Authorize(Policy = BrowserSessionAuthenticationHandler.AuthorizationPolicyName)]
    [HttpPost("session/logout")]
    [AllowDuringAccountDeletion]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (!TryReadBrowserClaims(out var claims))
        {
            return Unauthorized(BrowserSessionInvalid());
        }

        await sessions.RevokeAsync(claims.SessionKey, cancellationToken);
        cookies.Expire(Response);
        return NoContent();
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("google/challenge")]
    public async Task<ActionResult<GoogleChallengeDto>> CreateGoogleChallenge(
        CancellationToken cancellationToken) =>
        Ok(await googleSignInService.CreateLoginChallengeAsync(AuthClientKinds.Web, cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("google/exchange")]
    public async Task<ActionResult<BrowserAuthSessionDto>> ExchangeGoogle(
        GoogleCredentialDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var (identity, _) = await googleSignInService.ConsumeCredentialAsync(
                request,
                GoogleAuthPurposes.Login,
                cancellationToken);
            var resolved = await authService.ResolveIdentityContextAsync(identity, AuthClientKinds.Web, cancellationToken);
            return Ok(CreateResponse(await sessions.CreateAsync(
                resolved.User.Id,
                cancellationToken,
                resolved.UserIdentityId)));
        }
        catch (AccountLinkRequiredException)
        {
            return Conflict(new { code = AccountLinkRequiredException.Code, message = AccountLinkRequiredException.SafeMessage });
        }
        catch (EnvironmentAccessDeniedException)
        {
            return EnvironmentAccessDenied();
        }
        catch (Exception ex) when (ex is SecurityTokenException or UnauthorizedAccessException)
        {
            logger.LogWarning(
                "Google browser credential exchange failed. Reason={Reason}. No credential or identity claims were logged.",
                ClassifyGoogleCredentialFailure(ex));
            return Unauthorized(new { code = "google_credential_invalid", message = "Google sign-in could not be verified." });
        }
    }

    internal static string ClassifyGoogleCredentialFailure(Exception exception)
    {
        if (exception is EnvironmentAccessDeniedException) return EnvironmentAccessDeniedException.Code;
        var message = exception.Message;
        if (message.Contains("nonce", StringComparison.OrdinalIgnoreCase)) return "nonce_invalid";
        if (message.Contains("authorized party", StringComparison.OrdinalIgnoreCase)) return "authorized_party_invalid";
        if (message.Contains("issuer or subject", StringComparison.OrdinalIgnoreCase)) return "issuer_or_subject_invalid";
        if (message.Contains("email", StringComparison.OrdinalIgnoreCase)) return "email_unverified";
        if (message.Contains("challenge", StringComparison.OrdinalIgnoreCase)) return "challenge_invalid";
        if (message.Contains("different client", StringComparison.OrdinalIgnoreCase)) return "client_mismatch";
        if (message.Contains("token", StringComparison.OrdinalIgnoreCase)) return "jwt_invalid";
        return exception is UnauthorizedAccessException ? "credential_unauthorized" : "credential_invalid";
    }

    [Authorize(Policy = BrowserSessionAuthenticationHandler.AuthorizationPolicyName)]
    [HttpPost("identities/{identityId:int}/unlink")]
    public async Task<ActionResult<BrowserAuthSessionDto>> UnlinkIdentity(
        int identityId,
        IdentityUnlinkRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!TryReadBrowserClaims(out var claims))
        {
            return Unauthorized(BrowserSessionInvalid());
        }

        try
        {
            var replacement = await authService.UnlinkIdentityAsync(
                claims.UserId,
                identityId,
                claims.SessionKey,
                request.ReauthorizationGrant,
                cancellationToken,
                BrowserSessionOptions.ClientKind,
                "Web browser");
            cookies.Append(Response, replacement.RefreshToken, replacement.RefreshTokenExpiresAt);
            var csrfGrant = csrf.Issue(replacement.SessionKey, replacement.RefreshTokenExpiresAt);
            return Ok(new BrowserAuthSessionDto
            {
                User = replacement.User,
                ExpiresAt = replacement.RefreshTokenExpiresAt,
                AbsoluteExpiresAt = replacement.RefreshTokenExpiresAt,
                CsrfToken = csrfGrant.Token,
                CsrfExpiresAt = csrfGrant.ExpiresAt
            });
        }
        catch (IdentityReauthorizationException ex)
        {
            var status = ex.Code switch
            {
                "identity_reauthentication_required" => StatusCodes.Status428PreconditionRequired,
                "last_identity" or "identity_unlink_conflict" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status403Forbidden
            };
            return StatusCode(status, new { code = ex.Code, message = ex.SafeMessage });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    private async Task<BrowserAuthSessionDto> BuildResponseAsync(
        BrowserSessionClaims claims,
        CancellationToken cancellationToken)
    {
        var csrfGrant = csrf.Issue(claims.SessionKey, claims.ExpiresAt);
        return new BrowserAuthSessionDto
        {
            User = await authService.GetUserAsync(claims.UserId, cancellationToken, claims.SessionKey),
            ExpiresAt = claims.ExpiresAt,
            AbsoluteExpiresAt = claims.AbsoluteExpiresAt,
            CsrfToken = csrfGrant.Token,
            CsrfExpiresAt = csrfGrant.ExpiresAt
        };
    }

    private BrowserAuthSessionDto CreateResponse(BrowserSessionGrant grant)
    {
        cookies.Append(Response, grant.Secret, grant.ExpiresAt);
        var csrfGrant = csrf.Issue(grant.SessionKey, grant.ExpiresAt);
        return new BrowserAuthSessionDto
        {
            User = grant.User,
            ExpiresAt = grant.ExpiresAt,
            AbsoluteExpiresAt = grant.AbsoluteExpiresAt,
            CsrfToken = csrfGrant.Token,
            CsrfExpiresAt = csrfGrant.ExpiresAt
        };
    }

    private bool TryReadBrowserClaims(out BrowserSessionClaims claims)
    {
        claims = default;
        if (User.Identity?.AuthenticationType != BrowserSessionAuthenticationHandler.SchemeName ||
            !int.TryParse(User.FindFirstValue("kt_uid"), NumberStyles.None, CultureInfo.InvariantCulture, out var userId) ||
            string.IsNullOrWhiteSpace(User.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim)) ||
            !TryReadExpiry(BrowserSessionAuthenticationHandler.IdleExpiryClaim, out var expiresAt) ||
            !TryReadExpiry(BrowserSessionAuthenticationHandler.AbsoluteExpiryClaim, out var absoluteExpiresAt))
        {
            return false;
        }

        claims = new BrowserSessionClaims(
            userId,
            User.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim)!,
            expiresAt,
            absoluteExpiresAt);
        return true;
    }

    private bool TryReadExpiry(string claimType, out DateTimeOffset expiresAt)
    {
        expiresAt = default;
        return long.TryParse(
                   User.FindFirstValue(claimType),
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out var seconds) &&
               TryReadUnixTime(seconds, out expiresAt);
    }

    private static bool TryReadUnixTime(long seconds, out DateTimeOffset value)
    {
        try
        {
            value = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            value = default;
            return false;
        }
    }

    private static object BrowserSessionInvalid() => new
    {
        code = "browser_session_invalid",
        message = "The browser session is invalid or expired."
    };

    private ObjectResult EnvironmentAccessDenied() =>
        StatusCode(StatusCodes.Status403Forbidden, new
        {
            code = EnvironmentAccessDeniedException.Code,
            message = EnvironmentAccessDeniedException.SafeMessage
        });

    private string ReadBearerToken()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Microsoft access token is required.");
        }

        return authorization["Bearer ".Length..].Trim();
    }

    private readonly record struct BrowserSessionClaims(
        int UserId,
        string SessionKey,
        DateTimeOffset ExpiresAt,
        DateTimeOffset AbsoluteExpiresAt);
}
