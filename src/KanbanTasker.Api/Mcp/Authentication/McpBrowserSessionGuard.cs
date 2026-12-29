using System.Globalization;
using System.Security.Claims;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Mcp.Transport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authentication;

public sealed record McpVerifiedBrowserSession(int UserProfileId, string SessionKey, DateTimeOffset ExpiresAt);

/// <summary>Explicit first-party browser authentication for consent and connection management.</summary>
public sealed class McpBrowserSessionGuard(IOptionsMonitor<McpOptions> options, BrowserCsrfService csrf)
{
    public async Task<McpVerifiedBrowserSession?> AuthenticateAsync(HttpContext http, bool requireCsrf)
    {
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled || !McpRequestAuthority.Matches(http.Request, settings.Issuer))
        {
            return null;
        }

        // The new browser surface accepts only its actual session cookie, not app or
        // delegated bearer headers, an ambient principal, or a combination of them.
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        if (http.Request.Headers.Authorization.Count != 0)
        {
            return null;
        }

        var result = await http.AuthenticateAsync(BrowserSessionAuthenticationHandler.SchemeName);
        var principal = result.Principal;
        if (!result.Succeeded || principal?.Identity?.AuthenticationType != BrowserSessionAuthenticationHandler.SchemeName)
        {
            return null;
        }

        var session = ReadSession(principal);
        if (session is null || (requireCsrf && !HasValidCsrf(http, settings, session)))
        {
            return null;
        }

        http.User = principal;
        return session;
    }

    private bool HasValidCsrf(HttpContext http, McpOptions settings, McpVerifiedBrowserSession session)
    {
        return HttpMethods.IsPost(http.Request.Method) &&
               new BrowserSameOriginEndpoint(settings.Issuer).Allows(http.Request) &&
               csrf.Validate(http.Request.Headers["X-Kanban-Csrf"].ToString(), session.SessionKey, DateTimeOffset.UtcNow);
    }

    private static McpVerifiedBrowserSession? ReadSession(ClaimsPrincipal principal)
    {
        if (!int.TryParse(principal.FindFirstValue("kt_uid"), NumberStyles.None, CultureInfo.InvariantCulture, out var profile) ||
            profile <= 0 || principal.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim) is not { Length: > 0 } key ||
            !long.TryParse(principal.FindFirstValue(BrowserSessionAuthenticationHandler.IdleExpiryClaim),
                NumberStyles.None, CultureInfo.InvariantCulture, out var expiry) ||
            expiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || expiry > 253402300799)
        {
            return null;
        }

        return new McpVerifiedBrowserSession(profile, key, DateTimeOffset.FromUnixTimeSeconds(expiry));
    }
}
