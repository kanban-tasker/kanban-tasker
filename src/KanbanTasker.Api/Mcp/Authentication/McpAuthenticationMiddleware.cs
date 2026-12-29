using KanbanTasker.Api.Mcp.Admission;
using System.Globalization;
using System.Security.Claims;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Runs after framework authentication but before identity-based admission.</summary>
public sealed class McpAuthenticationMiddleware(RequestDelegate next, IOptionsMonitor<McpOptions> options)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null)
        {
            await next(http);
            return;
        }

        // Never merge an ambient app cookie with the delegated principal.
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        http.Response.Headers.CacheControl = "no-store";
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var admission = http.RequestServices.GetRequiredService<McpTransportAdmission>();
        var authentication = await http.AuthenticateAsync(McpAuthentication.Scheme);
        if (!authentication.Succeeded || !TryReadContext(authentication.Principal!, settings.Resource, out var context))
        {
            if (!await admission.ChargeAsync(http)) return;
            await http.ChallengeAsync(McpAuthentication.Scheme);
            return;
        }

        if (!await admission.ChargeAsync(http, context!.UserProfileId)) return;

        try
        {
            var authorization = http.RequestServices.GetRequiredService<DelegatedAuthorizationService>();
            await authorization.AuthorizeConnectionAsync(context!, http.RequestAborted);
        }
        catch (UnauthorizedAccessException)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        http.User = authentication.Principal!;
        http.Features.Set(new McpRequestIdentity(context!));
        try
        {
            await next(http);
        }
        finally
        {
            http.Features.Set<McpRequestIdentity>(null);
        }
    }

    private static bool TryReadContext(
        ClaimsPrincipal principal,
        string resource,
        out DelegatedExecutionContext? context)
    {
        context = null;
        var presenters = principal.GetPresenters();
        var audiences = principal.GetAudiences();
        var grantId = principal.GetAuthorizationId();

        if (principal.Identity?.IsAuthenticated != true ||
            !int.TryParse(principal.GetClaim(OpenIddictConstants.Claims.Subject), NumberStyles.None,
                CultureInfo.InvariantCulture, out var profileId) || profileId <= 0 ||
            presenters.Length != 1 || string.IsNullOrWhiteSpace(presenters[0]) ||
            audiences.Length != 1 || !string.Equals(audiences[0], resource, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(grantId) || string.IsNullOrWhiteSpace(principal.GetTokenId()))
        {
            return false;
        }

        context = new DelegatedExecutionContext(profileId, presenters[0], grantId, resource, McpConnectionConsent.EffectiveScopes(principal));
        return true;
    }
}
