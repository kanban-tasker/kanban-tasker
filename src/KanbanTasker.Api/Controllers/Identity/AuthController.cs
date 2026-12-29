using Asp.Versioning;
using System.Security.Claims;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController(
    KanbanAuthService authService,
    AppleSignInService appleSignInService,
    GoogleSignInService googleSignInService,
    MicrosoftTokenValidator microsoftTokenValidator,
    IdentityReauthorizationService identityReauthorizationService,
    IBillingGateway billingGateway,
    IAppleDeletionReauthorizationGrantService appleDeletionReauthorizationGrants,
    IApiAbuseEventLogger abuseEventLogger,
    IOptions<GoogleSignInOptions> googleSignInOptions,
    ILogger<AuthController> logger) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("microsoft/exchange")]
    public async Task<ActionResult<AuthSessionDto>> ExchangeMicrosoft(
        AuthSessionRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "auth_session_attempted", "attempted", provider: "microsoft", clientKind: request.ClientKind);
        try
        {
            var identity = await microsoftTokenValidator.ValidateAsync(ReadBearerToken(), cancellationToken);
            var session = await authService.SignInAsync(identity, request.ClientKind, request.DeviceName, cancellationToken);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: "microsoft", clientKind: request.ClientKind);
            return Ok(session);
        }
        catch (SecurityTokenException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "unauthorized", provider: "microsoft", clientKind: request.ClientKind);
            return Unauthorized(new
            {
                code = "microsoft_token_invalid",
                message = "Microsoft sign-in could not be verified."
            });
        }
        catch (EnvironmentAccessDeniedException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "environment_access_denied", provider: "microsoft", clientKind: request.ClientKind);
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "unauthorized", provider: "microsoft", clientKind: request.ClientKind);
            return Unauthorized(new
            {
                code = "microsoft_token_required",
                message = ex.Message
            });
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpGet("apple/authorize")]
    public async Task<IActionResult> AuthorizeApple(
        [FromQuery] string? returnUrl,
        [FromQuery] string? clientKind,
        CancellationToken cancellationToken,
        [FromQuery] string? entryPoint = null)
    {
        try
        {
            var url = await appleSignInService.CreateAuthorizeUrlAsync(
                returnUrl ?? string.Empty,
                clientKind ?? "web",
                userProfileId: null,
                cancellationToken,
                isMcpLogin: entryPoint == AccountPlatforms.Mcp);
            return Redirect(url);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Apple Sign-In authorize failed.");
            return Problem(
                title: "Apple Sign-In is unavailable",
                detail: "Apple Sign-In is not configured for this environment.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("apple/callback")]
    public async Task<IActionResult> AppleCallback(
        [FromForm(Name = "code")] string? code,
        [FromForm(Name = "id_token")] string? idToken,
        [FromForm(Name = "state")] string? state,
        CancellationToken cancellationToken)
    {
        try
        {
            var (identity, authState, authorizationCode) = await appleSignInService.HandleCallbackAsync(
                code ?? string.Empty,
                idToken ?? string.Empty,
                state ?? string.Empty,
                cancellationToken);
            if (authState.Purpose.Equals("reauthorize_delete", StringComparison.OrdinalIgnoreCase) &&
                authState.UserProfileId is > 0)
            {
                var grant = await appleDeletionReauthorizationGrants.CreateAsync(
                    authState.UserProfileId.Value,
                    authState.UserSessionId ?? throw new AppleDeletionReauthorizationException(
                        "Apple deletion reauthorization was not bound to an active Kanban session."),
                    identity.Issuer,
                    identity.Subject,
                    authorizationCode,
                    cancellationToken);
                return Redirect(AppendQuery(
                    AppendQuery(authState.ReturnUrl, "flow", "reauthorize_delete"),
                    "appleReauthorizationGrant",
                    grant));
            }

            if (authState.Purpose.Equals("reauthorize_unlink", StringComparison.OrdinalIgnoreCase) &&
                authState.UserProfileId is > 0 &&
                authState.TargetUserIdentityId is > 0)
            {
                var grant = await identityReauthorizationService.CreateAsync(
                    authState.UserProfileId.Value,
                    await ReadSessionKeyAsync(authState.UserSessionId, cancellationToken),
                    authState.TargetUserIdentityId.Value,
                    identity,
                    cancellationToken);
                return Redirect(AppendQuery(
                    AppendQuery(
                        AppendQuery(authState.ReturnUrl, "flow", "reauthorize_unlink"),
                        "identityReauthorizationGrant",
                        grant.ReauthorizationGrant),
                    "verifiedIdentityId",
                    grant.VerifiedIdentityId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (authState.Purpose.Equals("link", StringComparison.OrdinalIgnoreCase) && authState.UserProfileId is > 0)
            {
                try
                {
                    var link = await authService.LinkIdentityAsync(
                        authState.UserProfileId.Value,
                        identity,
                        cancellationToken,
                        authState.ClientKind,
                        "Apple sign-in link",
                        await ReadSessionKeyAsync(authState.UserSessionId, cancellationToken));
                    return Redirect(AppendQuery(
                        AppendQuery(
                            AppendQuery(authState.ReturnUrl, "flow", "link"),
                            "linked",
                            "apple"),
                        "result",
                        string.IsNullOrWhiteSpace(link.Result) ? "linked" : link.Result));
                }
                catch (IdentityLinkConflictException ex)
                {
                    logger.LogInformation(ex, "Apple Sign-In link failed because the identity is already linked elsewhere.");
                    return Redirect(AppendQuery(
                        AppendQuery(
                            AppendQuery(authState.ReturnUrl, "flow", "link"),
                            "appleLinkError",
                            IdentityLinkConflictException.Code),
                        "message",
                        IdentityLinkConflictException.SafeMessage));
                }
            }

            var resolved = await authService.ResolveIdentityContextAsync(identity, authState.ClientKind, cancellationToken,
                isMcpLogin: authState.IsMcpLogin == true);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: "apple", clientKind: authState.ClientKind);
            var oneTimeCode = await authService.CreateLoginCodeAsync(
                resolved.User.Id,
                authState.ClientKind,
                "Apple web sign-in",
                cancellationToken,
                resolved.UserIdentityId,
                isMcpLogin: authState.IsMcpLogin == true);
            return Redirect(AppendCode(AppendQuery(authState.ReturnUrl, "flow", "login"), oneTimeCode));
        }
        catch (Exception ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "failed", provider: "apple");
            if (ex is EnvironmentAccessDeniedException)
            {
                logger.LogInformation("Apple Sign-In callback was denied by the environment access policy.");
            }
            else
            {
                logger.LogWarning(ex, "Apple Sign-In callback failed.");
            }
            var redirect = await TryBuildAppleCallbackFailureRedirectAsync(
                state ?? string.Empty,
                ex,
                cancellationToken);
            if (!string.IsNullOrWhiteSpace(redirect))
            {
                return Redirect(redirect);
            }

            return Content("Authentication failed. You can return to Kanban Tasker and try again.", "text/plain");
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("apple/native")]
    public async Task<ActionResult<AuthSessionDto>> AppleNative(
        AppleNativeAuthRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "auth_session_attempted", "attempted", provider: "apple", clientKind: request.ClientKind);
        try
        {
            var identity = await appleSignInService.ValidateNativeTokenAsync(
                request.IdentityToken,
                request.Nonce,
                cancellationToken);
            var session = await authService.SignInAsync(identity, request.ClientKind, request.DeviceName, cancellationToken);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: "apple", clientKind: request.ClientKind);
            return Ok(session);
        }
        catch (SecurityTokenException ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "unauthorized", provider: "apple", clientKind: request.ClientKind);
            logger.LogWarning(ex, "Apple native token validation failed.");
            return Unauthorized();
        }
        catch (EnvironmentAccessDeniedException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "environment_access_denied", provider: "apple", clientKind: request.ClientKind);
            return EnvironmentAccessDenied();
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("session/exchange-code")]
    public async Task<ActionResult<AuthSessionDto>> ExchangeCode(
        AuthCodeExchangeRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "auth_session_attempted", "attempted", provider: "kanban_code", clientKind: request.ClientKind);
        try
        {
            if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.ClientKind))
                return BadRequest();
            var code = request.Code;
            if (code.StartsWith("native.", StringComparison.Ordinal))
            {
                var native = HttpContext.RequestServices.GetService<NativeSignIn>();
                if (native is null) return Unauthorized();
                code = native.Redeem(request.ClientKind, code);
            }
            var session = await authService.ExchangeLoginCodeAsync(
                code,
                request.ClientKind,
                request.DeviceName,
                cancellationToken);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: "kanban_code", clientKind: request.ClientKind);
            return Ok(session);
        }
        catch (EnvironmentAccessDeniedException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "environment_access_denied", provider: "kanban_code", clientKind: request.ClientKind);
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "unauthorized", provider: "kanban_code", clientKind: request.ClientKind);
            return Unauthorized(new
            {
                code = "login_code_invalid",
                message = ex.Message
            });
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.SessionRefresh)]
    [HttpPost("session/refresh")]
    public async Task<ActionResult<AuthSessionDto>> Refresh(
        AuthRefreshRequestDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "auth_session_refresh_attempted", "attempted", clientKind: request.ClientKind);
        try
        {
            var session = await authService.RefreshSessionAsync(
                request.RefreshToken,
                request.ClientKind,
                request.DeviceName,
                cancellationToken);
            abuseEventLogger.Record(HttpContext, "auth_session_refresh_succeeded", "succeeded", clientKind: request.ClientKind);
            return Ok(session);
        }
        catch (EnvironmentAccessDeniedException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_refresh_failed", "environment_access_denied", clientKind: request.ClientKind);
            return EnvironmentAccessDenied();
        }
        catch (UnauthorizedAccessException ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_refresh_failed", "unauthorized", clientKind: request.ClientKind);
            return Unauthorized(new
            {
                code = "session_expired",
                message = ex.Message
            });
        }
    }

    [AllowAnonymous]
    [HttpPost("session/logout")]
    public async Task<IActionResult> Logout(AuthLogoutRequestDto request, CancellationToken cancellationToken)
    {
        await authService.LogoutAsync(request.RefreshToken, cancellationToken);
        return NoContent();
    }

    public sealed record WorkspaceChoiceRequest(string Choice);

    [Authorize]
    [HttpPost("~/api/v{version:apiVersion}/account/workspace-choice")]
    public async Task<IActionResult> ReportWorkspaceChoice(WorkspaceChoiceRequest request, CancellationToken cancellationToken)
    {
        if (request.Choice != "stay-local")
            return BadRequest(new { code = "invalid_workspace_choice" });

        try
        {
            return await authService.ReportStayLocalAsync(ReadUserId(User), ReadSessionKey(User), cancellationToken)
                ? NoContent()
                : Forbid();
        }
        catch (UnauthorizedAccessException)
        {
            // A device can still hold an unexpired token after the profile is removed.
            return Unauthorized();
        }
    }

    [Authorize]
    [HttpGet("me")]
    [AllowDuringAccountDeletion]
    public async Task<ActionResult<AuthUserDto>> Me(CancellationToken cancellationToken)
    {
        var userId = ReadUserId(User);
        return Ok(await authService.GetUserAsync(userId, cancellationToken, ReadSessionKey(User)));
    }

    [Authorize]
    [HttpGet("identities")]
    [AllowDuringAccountDeletion]
    public async Task<ActionResult<IReadOnlyList<UserIdentityDto>>> Identities(CancellationToken cancellationToken)
    {
        var user = await authService.GetUserAsync(ReadUserId(User), cancellationToken);
        return Ok(user.Identities);
    }

    [Authorize]
    [HttpPatch("billing-contact")]
    public async Task<ActionResult<AuthUserDto>> UpdateBillingContact(
        BillingContactUpdateRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var userId = ReadUserId(User);
            var contact = await authService.PrepareBillingContactUpdateAsync(
                userId,
                request.Email,
                cancellationToken);
            await billingGateway.UpdateAccountContactAsync(
                userId.ToString(),
                contact.Email,
                contact.DisplayName,
                cancellationToken);
            return Ok(await authService.SetBillingContactAsync(userId, contact, cancellationToken));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                code = "billing_email_invalid",
                message = ex.Message
            });
        }
        catch (BillingGatewayException ex)
        {
            Response.ForwardBillingRetryAfter(ex);
            return Problem(
                title: "Billing contact could not be updated",
                detail: ex.Detail,
                statusCode: (int)ex.StatusCode,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = ex.Code ?? "billing_contact_sync_failed",
                    ["billingTraceId"] = ex.TraceId
                });
        }
    }

    [Authorize]
    [HttpPost("apple/deletion-reauthorization")]
    [AllowDuringAccountDeletion]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> StartAppleDeletionReauthorization(
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        var url = await appleSignInService.CreateDeletionReauthorizationUrlAsync(
            request.ReturnUrl,
            string.IsNullOrWhiteSpace(request.ClientKind) ? AuthClientKinds.Android : request.ClientKind,
            ReadUserId(User),
            ReadSessionKey(User),
            cancellationToken);
        return Ok(new ProviderAuthorizeUrlDto { AuthorizeUrl = url });
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpGet("google/authorize")]
    public async Task<IActionResult> AuthorizeGoogle(
        [FromQuery] string? returnUrl,
        [FromQuery] string? clientKind,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = await googleSignInService.CreateBrokerAuthorizeUrlAsync(
                returnUrl ?? string.Empty,
                clientKind ?? AuthClientKinds.WinUi,
                cancellationToken: cancellationToken);
            return Redirect(url);
        }
        catch (Exception ex)
        {
            if (ex is GoogleSignInUnavailableException) throw;
            logger.LogWarning(ex, "Google browser authorization could not be started.");
            return Problem("Google sign-in is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpGet("google/callback")]
    public async Task<IActionResult> GoogleCallback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            try
            {
                var canceledState = await googleSignInService.ConsumeBrokerStateAsync(
                    state ?? string.Empty,
                    cancellationToken);
                return ReturnGoogleResult(BuildGoogleErrorReturn(
                    canceledState,
                    error.Equals("access_denied", StringComparison.OrdinalIgnoreCase)
                        ? "google_auth_canceled"
                        : "google_auth_failed",
                    error.Equals("access_denied", StringComparison.OrdinalIgnoreCase)
                        ? "Google sign-in was canceled."
                        : "Google sign-in could not be completed."));
            }
            catch (Exception ex)
            {
                abuseEventLogger.Record(HttpContext, "auth_session_failed", "invalid_state", provider: "google");
                logger.LogWarning(ex, "Google browser cancellation returned an invalid state.");
                return Content("Google sign-in could not be completed. You can return to Kanban Tasker.", "text/plain");
            }
        }

        AuthStateEntity? authState = null;
        try
        {
            var callback = await googleSignInService.HandleBrokerCallbackAsync(
                code ?? string.Empty,
                state ?? string.Empty,
                cancellationToken);
            var identity = callback.Identity;
            authState = callback.State;
            if (authState.Purpose == GoogleAuthPurposes.Link && authState.UserProfileId is > 0)
            {
                var linked = await authService.LinkIdentityAsync(
                    authState.UserProfileId.Value,
                    identity,
                    cancellationToken,
                    authState.ClientKind,
                    "Google sign-in link",
                    await ReadSessionKeyAsync(authState.UserSessionId, cancellationToken));
                return ReturnGoogleResult(AppendQuery(
                    AppendQuery(AppendQuery(authState.ReturnUrl, "flow", "link"), "linked", "google"),
                    "result",
                    string.IsNullOrWhiteSpace(linked.Result) ? "linked" : linked.Result));
            }

            if (authState.Purpose == GoogleAuthPurposes.IdentityReauthorization &&
                authState.UserProfileId is > 0 && authState.TargetUserIdentityId is > 0)
            {
                var grant = await identityReauthorizationService.CreateAsync(
                    authState.UserProfileId.Value,
                    await ReadSessionKeyAsync(authState.UserSessionId, cancellationToken),
                    authState.TargetUserIdentityId.Value,
                    identity,
                    cancellationToken);
                return ReturnGoogleResult(AppendQuery(
                    AppendQuery(AppendQuery(authState.ReturnUrl, "flow", "reauthorize_unlink"),
                        "identityReauthorizationGrant", grant.ReauthorizationGrant),
                    "verifiedIdentityId", grant.VerifiedIdentityId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            var resolved = await authService.ResolveIdentityContextAsync(identity, authState.ClientKind, cancellationToken,
                isMcpLogin: false);
            var oneTimeCode = await authService.CreateLoginCodeAsync(
                resolved.User.Id,
                authState.ClientKind,
                "Google browser sign-in",
                cancellationToken,
                resolved.UserIdentityId);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: "google", clientKind: authState.ClientKind);
            return ReturnGoogleResult(AppendCode(AppendQuery(authState.ReturnUrl, "flow", "login"), oneTimeCode));
        }
        catch (AccountLinkRequiredException)
        {
            return authState == null
                ? Conflict(new { code = AccountLinkRequiredException.Code, message = AccountLinkRequiredException.SafeMessage })
                : ReturnGoogleResult(BuildGoogleErrorReturn(
                    authState,
                    AccountLinkRequiredException.Code,
                    AccountLinkRequiredException.SafeMessage));
        }
        catch (IdentityLinkConflictException)
        {
            return authState == null
                ? Conflict(new
                {
                    code = IdentityLinkConflictException.Code,
                    message = IdentityLinkConflictException.SafeMessage
                })
                : ReturnGoogleResult(BuildGoogleErrorReturn(
                    authState,
                    IdentityLinkConflictException.Code,
                    IdentityLinkConflictException.SafeMessage));
        }
        catch (Exception ex)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "failed", provider: "google");
            logger.LogWarning(ex, "Google browser callback failed.");
            return authState == null
                ? Content("Authentication failed. You can return to Kanban Tasker and try again.", "text/plain")
                : ReturnGoogleResult(BuildGoogleErrorReturn(
                    authState,
                    "google_auth_failed",
                    "Google sign-in could not be completed. Try again."));
        }
    }

    private static string BuildGoogleErrorReturn(AuthStateEntity state, string code, string message) =>
        AppendQuery(
            AppendQuery(
                AppendQuery(state.ReturnUrl, "flow", state.Purpose),
                "googleAuthError",
                code),
            "message",
            message);

    private IActionResult ReturnGoogleResult(string target)
    {
        var allowedReturnUrls = googleSignInOptions.Value.AllowedReturnUrls;
        if (!ExternalAppReturnPage.CanHandle(target, allowedReturnUrls))
        {
            return Redirect(target);
        }

        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";
        Response.Headers.Append("Referrer-Policy", "no-referrer");
        Response.Headers.Append(
            "Content-Security-Policy",
            "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'");
        return Content(ExternalAppReturnPage.Create(target, allowedReturnUrls), "text/html; charset=utf-8");
    }

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("google/challenge")]
    public async Task<ActionResult<GoogleChallengeDto>> CreateGoogleLoginChallenge(
        AuthSessionRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await googleSignInService.CreateLoginChallengeAsync(request.ClientKind, cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("google/exchange")]
    public async Task<ActionResult<AuthSessionDto>> ExchangeGoogle(
        GoogleCredentialDto request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "auth_session_attempted", "attempted", provider: GoogleSignInService.Provider, clientKind: request.ClientKind);
        try
        {
            var (identity, _) = await googleSignInService.ConsumeCredentialAsync(
                request,
                GoogleAuthPurposes.Login,
                cancellationToken);
            var session = await authService.SignInAsync(identity, request.ClientKind, request.DeviceName, cancellationToken);
            abuseEventLogger.Record(HttpContext, "auth_session_succeeded", "succeeded", provider: GoogleSignInService.Provider, clientKind: request.ClientKind);
            return Ok(session);
        }
        catch (AccountLinkRequiredException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", AccountLinkRequiredException.Code, provider: GoogleSignInService.Provider, clientKind: request.ClientKind);
            return Conflict(new { code = AccountLinkRequiredException.Code, message = AccountLinkRequiredException.SafeMessage });
        }
        catch (EnvironmentAccessDeniedException)
        {
            abuseEventLogger.Record(
                HttpContext,
                "auth_session_failed",
                EnvironmentAccessDeniedException.Code,
                provider: GoogleSignInService.Provider,
                clientKind: request.ClientKind);
            return EnvironmentAccessDenied();
        }
        catch (Exception ex) when (ex is SecurityTokenException or UnauthorizedAccessException)
        {
            abuseEventLogger.Record(HttpContext, "auth_session_failed", "unauthorized", provider: GoogleSignInService.Provider, clientKind: request.ClientKind);
            return Unauthorized(new { code = "google_credential_invalid", message = "Google sign-in could not be verified." });
        }
    }

    [Authorize]
    [HttpPost("identities/microsoft/link")]
    public async Task<ActionResult<IdentityLinkResponseDto>> LinkMicrosoft(
        MicrosoftIdentityLinkRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var identity = await microsoftTokenValidator.ValidateAsync(request.AccessToken, cancellationToken);
            return Ok(await authService.LinkIdentityAsync(
                ReadUserId(User),
                identity,
                cancellationToken,
                request.ClientKind,
                request.DeviceName,
                ReadSessionKey(User)));
        }
        catch (SecurityTokenException)
        {
            return Unauthorized();
        }
        catch (EnvironmentAccessDeniedException)
        {
            return EnvironmentAccessDenied();
        }
        catch (IdentityLinkConflictException)
        {
            return Conflict(new
            {
                code = IdentityLinkConflictException.Code,
                message = IdentityLinkConflictException.SafeMessage
            });
        }
    }

    [Authorize]
    [HttpPost("identities/apple/link")]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> StartLinkApple(
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = ReadUserId(User);
        var url = await appleSignInService.CreateLinkAuthorizeUrlAsync(
            request.ReturnUrl,
            string.IsNullOrWhiteSpace(request.ClientKind) ? "web" : request.ClientKind,
            userId,
            ReadSessionKey(User),
            cancellationToken);
        return Ok(new ProviderAuthorizeUrlDto { AuthorizeUrl = url });
    }

    [Authorize]
    [HttpGet("identities/apple/link")]
    public async Task<IActionResult> LinkApple(
        [FromQuery] string? returnUrl,
        [FromQuery] string? clientKind,
        CancellationToken cancellationToken)
    {
        var userId = ReadUserId(User);
        var url = await appleSignInService.CreateLinkAuthorizeUrlAsync(
            returnUrl ?? string.Empty,
            clientKind ?? "web",
            userId,
            ReadSessionKey(User),
            cancellationToken);
        return Redirect(url);
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/{identityId:int}/unlink/reauthorization/microsoft")]
    public async Task<ActionResult<IdentityReauthorizationGrantDto>> ReauthorizeIdentityUnlinkWithMicrosoft(
        int identityId,
        IdentityReauthorizationRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var identity = await microsoftTokenValidator.ValidateAsync(request.AccessToken, cancellationToken);
            return Ok(await identityReauthorizationService.CreateAsync(
                ReadUserId(User),
                ReadSessionKey(User),
                identityId,
                identity,
                cancellationToken));
        }
        catch (SecurityTokenException)
        {
            return Unauthorized(new { code = "microsoft_token_invalid", message = "Microsoft sign-in could not be verified." });
        }
        catch (IdentityReauthorizationException ex)
        {
            return IdentityReauthorizationFailure(ex);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpGet("identities/google/link/authorize")]
    public async Task<IActionResult> AuthorizeGoogleLink(
        [FromQuery] string? returnUrl,
        [FromQuery] string? clientKind,
        CancellationToken cancellationToken)
    {
        var url = await googleSignInService.CreateBrokerAuthorizeUrlAsync(
            returnUrl ?? string.Empty,
            clientKind ?? AuthClientKinds.WinUi,
            GoogleAuthPurposes.Link,
            ReadUserId(User),
            ReadSessionKey(User),
            cancellationToken: cancellationToken);
        return Redirect(url);
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/google/link/authorize")]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> CreateGoogleLinkAuthorizeUrl(
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        var url = await googleSignInService.CreateBrokerAuthorizeUrlAsync(
            request.ReturnUrl,
            string.IsNullOrWhiteSpace(request.ClientKind) ? AuthClientKinds.WinUi : request.ClientKind,
            GoogleAuthPurposes.Link,
            ReadUserId(User),
            ReadSessionKey(User),
            cancellationToken: cancellationToken);
        return Ok(new ProviderAuthorizeUrlDto { AuthorizeUrl = url });
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpGet("identities/{identityId:int}/unlink/reauthorization/google/authorize")]
    public async Task<IActionResult> AuthorizeGoogleIdentityReauthorization(
        int identityId,
        [FromQuery] string? returnUrl,
        [FromQuery] string? clientKind,
        CancellationToken cancellationToken)
    {
        var url = await googleSignInService.CreateBrokerAuthorizeUrlAsync(
            returnUrl ?? string.Empty,
            clientKind ?? AuthClientKinds.WinUi,
            GoogleAuthPurposes.IdentityReauthorization,
            ReadUserId(User),
            ReadSessionKey(User),
            identityId,
            cancellationToken);
        return Redirect(url);
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/{identityId:int}/unlink/reauthorization/google/authorize")]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> CreateGoogleIdentityReauthorizationAuthorizeUrl(
        int identityId,
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        var url = await googleSignInService.CreateBrokerAuthorizeUrlAsync(
            request.ReturnUrl,
            string.IsNullOrWhiteSpace(request.ClientKind) ? AuthClientKinds.WinUi : request.ClientKind,
            GoogleAuthPurposes.IdentityReauthorization,
            ReadUserId(User),
            ReadSessionKey(User),
            identityId,
            cancellationToken);
        return Ok(new ProviderAuthorizeUrlDto { AuthorizeUrl = url });
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/google/link/challenge")]
    public async Task<ActionResult<GoogleChallengeDto>> CreateGoogleLinkChallenge(
        AuthSessionRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await googleSignInService.CreateLinkChallengeAsync(
            ReadUserId(User),
            ReadSessionKey(User),
            request.ClientKind,
            cancellationToken));

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/google/link")]
    public async Task<ActionResult<IdentityLinkResponseDto>> LinkGoogle(
        GoogleCredentialDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var (identity, challenge) = await googleSignInService.ConsumeCredentialAsync(
                request,
                GoogleAuthPurposes.Link,
                cancellationToken);
            EnsureChallengeOwner(challenge, ReadUserId(User));
            return Ok(await authService.LinkIdentityAsync(
                ReadUserId(User),
                identity,
                cancellationToken,
                request.ClientKind,
                request.DeviceName,
                ReadSessionKey(User)));
        }
        catch (Exception ex) when (ex is SecurityTokenException or UnauthorizedAccessException)
        {
            return Unauthorized(new { code = "google_credential_invalid", message = "Google sign-in could not be verified." });
        }
        catch (IdentityLinkConflictException)
        {
            return Conflict(new
            {
                code = IdentityLinkConflictException.Code,
                message = IdentityLinkConflictException.SafeMessage
            });
        }
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/{identityId:int}/unlink/reauthorization/apple")]
    public async Task<ActionResult<ProviderAuthorizeUrlDto>> ReauthorizeIdentityUnlinkWithApple(
        int identityId,
        ProviderConnectRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = await appleSignInService.CreateIdentityUnlinkReauthorizationUrlAsync(
                request.ReturnUrl,
                string.IsNullOrWhiteSpace(request.ClientKind) ? AuthClientKinds.Web : request.ClientKind,
                ReadUserId(User),
                ReadSessionKey(User),
                identityId,
                cancellationToken);
            return Ok(new ProviderAuthorizeUrlDto { AuthorizeUrl = url });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/{identityId:int}/unlink/reauthorization/google/challenge")]
    public async Task<ActionResult<GoogleChallengeDto>> CreateGoogleIdentityReauthorizationChallenge(
        int identityId,
        AuthSessionRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await googleSignInService.CreateIdentityReauthorizationChallengeAsync(
            ReadUserId(User),
            ReadSessionKey(User),
            identityId,
            request.ClientKind,
            cancellationToken));

    [Authorize]
    [EnableRateLimiting(ApiRateLimitPolicies.AuthSession)]
    [HttpPost("identities/{identityId:int}/unlink/reauthorization/google")]
    public async Task<ActionResult<IdentityReauthorizationGrantDto>> ReauthorizeIdentityUnlinkWithGoogle(
        int identityId,
        GoogleCredentialDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var (identity, challenge) = await googleSignInService.ConsumeCredentialAsync(
                request,
                GoogleAuthPurposes.IdentityReauthorization,
                cancellationToken);
            EnsureChallengeOwner(challenge, ReadUserId(User), identityId);
            return Ok(await identityReauthorizationService.CreateAsync(
                ReadUserId(User),
                ReadSessionKey(User),
                identityId,
                identity,
                cancellationToken));
        }
        catch (Exception ex) when (ex is SecurityTokenException or UnauthorizedAccessException)
        {
            return Unauthorized(new { code = "google_credential_invalid", message = "Google sign-in could not be verified." });
        }
        catch (IdentityReauthorizationException ex)
        {
            return IdentityReauthorizationFailure(ex);
        }
    }

    [Authorize]
    [HttpPost("identities/{identityId:int}/unlink")]
    public async Task<ActionResult<AuthSessionDto>> UnlinkIdentity(
        int identityId,
        IdentityUnlinkRequestDto request,
        CancellationToken cancellationToken)
    {
        if (User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName)
        {
            return BadRequest(new
            {
                code = "browser_unlink_endpoint_required",
                message = "Use the browser identity endpoint for this session."
            });
        }

        try
        {
            return Ok(await authService.UnlinkIdentityAsync(
                ReadUserId(User),
                identityId,
                ReadSessionKey(User),
                request.ReauthorizationGrant,
                cancellationToken,
                request.ClientKind,
                request.DeviceName));
        }
        catch (IdentityReauthorizationException ex)
        {
            return IdentityReauthorizationFailure(ex);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    private static int ReadUserId(ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue("kt_uid") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        return int.TryParse(value, out var id) ? id : throw new UnauthorizedAccessException("Kanban session user id is missing.");
    }

    private static void EnsureChallengeOwner(AuthStateEntity challenge, int userProfileId, int? targetIdentityId = null)
    {
        if (challenge.UserProfileId != userProfileId ||
            (targetIdentityId.HasValue && challenge.TargetUserIdentityId != targetIdentityId))
        {
            throw new UnauthorizedAccessException("Google sign-in challenge does not belong to this session.");
        }
    }

    private ObjectResult IdentityReauthorizationFailure(IdentityReauthorizationException exception)
    {
        var status = exception.Code switch
        {
            "identity_reauthentication_required" => StatusCodes.Status428PreconditionRequired,
            "last_identity" or "identity_unlink_conflict" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status403Forbidden
        };
        return StatusCode(status, new { code = exception.Code, message = exception.SafeMessage });
    }

    private async Task<string> ReadSessionKeyAsync(int? userSessionId, CancellationToken cancellationToken)
    {
        if (userSessionId is not > 0)
        {
            throw new UnauthorizedAccessException("An active Kanban session is required.");
        }

        return await authService.GetSessionKeyAsync(userSessionId.Value, cancellationToken);
    }

    private static string ReadSessionKey(ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue("sid") ??
                    principal.FindFirstValue(ClaimTypes.Sid) ??
                    principal.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim);
        return string.IsNullOrWhiteSpace(value)
            ? throw new UnauthorizedAccessException("An active Kanban session is required.")
            : value;
    }

    private string ReadBearerToken()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Microsoft access token is required.");
        }

        return authorization["Bearer ".Length..].Trim();
    }

    private static string AppendCode(string returnUrl, string code)
    {
        return AppendQuery(returnUrl, "code", code);
    }

    private static string AppendQuery(string returnUrl, string name, string value)
    {
        var separator = returnUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{returnUrl}{separator}{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}";
    }

    private async Task<string?> TryBuildAppleCallbackFailureRedirectAsync(
        string state,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var storedState = await appleSignInService.TryGetStoredStateAsync(state, cancellationToken);
        if (storedState == null ||
            string.IsNullOrWhiteSpace(storedState.ReturnUrl))
        {
            return null;
        }

        if (storedState.Purpose.Equals("link", StringComparison.OrdinalIgnoreCase))
        {
            var code = exception is EnvironmentAccessDeniedException
                ? EnvironmentAccessDeniedException.Code
                : exception is IdentityLinkConflictException
                    ? IdentityLinkConflictException.Code
                    : "apple_link_failed";
            var message = exception is EnvironmentAccessDeniedException
                ? EnvironmentAccessDeniedException.SafeMessage
                : exception is IdentityLinkConflictException
                    ? IdentityLinkConflictException.SafeMessage
                    : "Apple sign-in linking could not be completed. Try again from Settings.";

            return AppendQuery(
                AppendQuery(
                    AppendQuery(storedState.ReturnUrl, "flow", "link"),
                    "appleLinkError",
                    code),
                "message",
                message);
        }

        if (storedState.Purpose.Equals("reauthorize_delete", StringComparison.OrdinalIgnoreCase))
        {
            var code = exception is AppleDeletionReauthorizationException
                ? AppleDeletionReauthorizationException.Code
                : "apple_deletion_reauthorization_failed";
            return AppendQuery(
                AppendQuery(
                    AppendQuery(storedState.ReturnUrl, "flow", "reauthorize_delete"),
                    "appleReauthorizationError",
                    code),
                "message",
                "Apple reauthorization could not be completed. Sign in with Apple again.");
        }

        if (storedState.Purpose.Equals("reauthorize_unlink", StringComparison.OrdinalIgnoreCase))
        {
            var code = exception is IdentityReauthorizationException reauthorization
                ? reauthorization.Code
                : "identity_reauthentication_invalid";
            var message = exception is IdentityReauthorizationException known
                ? known.SafeMessage
                : "Identity verification could not be completed. Try again from Settings.";
            return AppendQuery(
                AppendQuery(
                    AppendQuery(storedState.ReturnUrl, "flow", "reauthorize_unlink"),
                    "identityReauthorizationError",
                    code),
                "message",
                message);
        }

        var signInCode = exception is EnvironmentAccessDeniedException
            ? EnvironmentAccessDeniedException.Code
            : exception is IdentityLinkConflictException
                ? IdentityLinkConflictException.Code
                : "apple_sign_in_failed";
        var signInMessage = exception is EnvironmentAccessDeniedException
            ? EnvironmentAccessDeniedException.SafeMessage
            : exception is IdentityLinkConflictException
                ? IdentityLinkConflictException.SafeMessage
                : "Apple sign-in could not be completed. Try again.";

        return AppendQuery(
            AppendQuery(
                AppendQuery(storedState.ReturnUrl, "flow", "login"),
                "appleAuthError",
                signInCode),
            "message",
            signInMessage);
    }

    private ObjectResult EnvironmentAccessDenied() =>
        StatusCode(StatusCodes.Status403Forbidden, new
        {
            code = EnvironmentAccessDeniedException.Code,
            message = EnvironmentAccessDeniedException.SafeMessage
        });
}
