using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class BrowserSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> schemeOptions,
    ILoggerFactory logger,
    UrlEncoder encoder,
    BrowserSessionService sessions,
    BrowserSessionCookieService cookies)
    : AuthenticationHandler<AuthenticationSchemeOptions>(schemeOptions, logger, encoder)
{
    public const string SchemeName = "BrowserSession";
    public const string AuthorizationPolicyName = "BrowserSessionOnly";
    public const string SessionKeyClaim = "browser_sid";
    public const string IdleExpiryClaim = "browser_idle_exp";
    public const string AbsoluteExpiryClaim = "browser_abs_exp";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = cookies.Read(Request);
        if (string.IsNullOrWhiteSpace(secret))
        {
            return AuthenticateResult.NoResult();
        }

        var session = await sessions.ValidateAsync(secret, Context.RequestAborted);
        if (session == null)
        {
            cookies.Expire(Response);
            return AuthenticateResult.Fail("Browser session expired.");
        }

        if (session.CookieShouldBeRefreshed)
        {
            cookies.Append(Response, secret, session.ExpiresAt);
        }

        var claims = new[]
        {
            new Claim("kt_uid", session.UserProfileId.ToString(CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.NameIdentifier, session.UserProfileId.ToString(CultureInfo.InvariantCulture)),
            new Claim("sid", session.SessionKey),
            new Claim(SessionKeyClaim, session.SessionKey),
            new Claim(IdleExpiryClaim, session.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new Claim(AbsoluteExpiryClaim, session.AbsoluteExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
