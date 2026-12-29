using System.Globalization;
using KanbanTasker.Api.Mcp.Admission;
using KanbanTasker.Api.RateLimiting;
using System.Security.Claims;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>
/// Uses only the principal extracted from a validated code or refresh token.
/// Framework handlers own PKCE, client binding and token generation.
/// </summary>
public sealed class McpTokenExchangeHandler(
    DelegatedCredentialAccess access,
    McpGrantUsageStore usage,
    McpOAuthUserAdmission admission,
    IOptionsMonitor<McpOptions> options,
    TimeProvider timeProvider)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleTokenRequestContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        var settings = options.CurrentValue;
        if (!settings.HasValidAccessTokenLifetime())
        {
            context.Reject(OpenIddictConstants.Errors.TemporarilyUnavailable,
                "Connection configuration is unavailable. Retry this exchange later.");
            return;
        }

        var delegated = ReadValidatedIdentity(context, settings.Resource);
        if (delegated is null)
        {
            Reject(context);
            return;
        }

        // The framework has validated the code/refresh identity. Bound this account's
        // exchange work before live grant and Billing dependency reads.
        var admitted = await admission.AcquireAsync(delegated.UserProfileId, context.CancellationToken);
        if (admitted.Outcome != RateLimitOutcome.Granted)
        {
            context.Reject(OpenIddictConstants.Errors.TemporarilyUnavailable,
                "Connection capacity is unavailable. Retry this exchange later.");
            return;
        }

        DelegatedGrantSnapshot grant;
        try
        {
            grant = await access.AuthorizeAsync(delegated, context.CancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            Reject(context);
            return;
        }
        catch (BillingFeatureDeniedException exception)
        {
            if (exception.BillingState == "unavailable")
            {
                context.Reject(OpenIddictConstants.Errors.TemporarilyUnavailable,
                    "Product access could not be verified. Retry this exchange later.");
            }
            else
            {
                Reject(context);
            }

            return;
        }

        if (!ApplyCurrentScopes(context, grant, settings))
        {
            return;
        }

        var observedAt = timeProvider.GetUtcNow();
        if (!await usage.RenewAsync(grant.Id, observedAt, context.CancellationToken))
        {
            Reject(context);
            return;
        }

        ApplyBoundedLifetimes(context, grant.AbsoluteExpiresAt - observedAt,
            TimeSpan.FromSeconds(settings.AccessTokenLifetimeSeconds));
    }

    private static DelegatedExecutionContext? ReadValidatedIdentity(
        OpenIddictServerEvents.HandleTokenRequestContext context,
        string resource)
    {
        var principal = context.Principal;
        var request = context.Request;
        if (principal is null || (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType()))
        {
            return null;
        }

        if (!int.TryParse(principal.GetClaim(OpenIddictConstants.Claims.Subject), NumberStyles.None,
                CultureInfo.InvariantCulture, out var profileId) || profileId <= 0 ||
            string.IsNullOrWhiteSpace(principal.GetAuthorizationId()))
        {
            return null;
        }

        if (principal.GetPresenters() is not [var clientId] || clientId != request.ClientId ||
            !HasBoundResource(principal, request, resource))
        {
            return null;
        }

        return new DelegatedExecutionContext(profileId, clientId,
            principal.GetAuthorizationId()!, resource, McpConnectionConsent.EffectiveScopes(principal));
    }

    private static bool HasBoundResource(ClaimsPrincipal principal, OpenIddictRequest request, string resource)
    {
        return principal.GetResources() is [var granted] && granted == resource &&
               request.GetResources() is [var requested] && requested == resource;
    }

    private static bool ApplyCurrentScopes(
        OpenIddictServerEvents.HandleTokenRequestContext context,
        DelegatedGrantSnapshot grant,
        McpOptions settings)
    {
        var principal = context.Principal!;
        var connect = principal.HasScope(McpConnectionConsent.Scope);
        var allowed = McpConnectionConsent.EffectiveScopes(principal)
            .Where(scope => grant.Scopes.Contains(scope) && McpAuthorizationRequestPolicy.IsEnabled(scope, settings))
            .ToHashSet(StringComparer.Ordinal);
        var requested = context.Request.GetScopes();
        if (requested.Length != 0)
        {
            if (requested.Any(scope => !principal.HasScope(scope) || (scope != McpConnectionConsent.Scope && !allowed.Contains(scope))))
            {
                context.Reject(OpenIddictConstants.Errors.InvalidScope, "The requested permissions are unavailable.");
                return false;
            }

            if (connect && requested.Contains(McpConnectionConsent.Scope))
            {
                if (!requested.Contains(OpenIddictConstants.Scopes.OfflineAccess))
                    allowed.Remove(OpenIddictConstants.Scopes.OfflineAccess);
            }
            else
            {
                allowed.IntersectWith(requested);
            }
        }

        if (!allowed.Any(DelegatedScopes.All.Contains) ||
            (context.Request.IsRefreshTokenGrantType() && !grant.Scopes.Contains(OpenIddictConstants.Scopes.OfflineAccess)))
        {
            Reject(context);
            return false;
        }

        McpConnectionConsent.SetPermissions(principal, connect, allowed);
        principal.SetResources(settings.Resource);
        return true;
    }

    private static void ApplyBoundedLifetimes(
        OpenIddictServerEvents.HandleTokenRequestContext context,
        TimeSpan remaining,
        TimeSpan accessTokenLifetime)
    {
        if (remaining <= TimeSpan.Zero)
        {
            Reject(context);
            return;
        }

        var principal = context.Principal!;
        principal.SetAccessTokenLifetime(remaining < accessTokenLifetime ? remaining : accessTokenLifetime);
        principal.SetRefreshTokenLifetime(remaining < TimeSpan.FromDays(30) ? remaining : TimeSpan.FromDays(30));
    }

    private static void Reject(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        context.Reject(OpenIddictConstants.Errors.InvalidGrant, "The connection is no longer authorized. Reconnect to continue.");
    }
}
