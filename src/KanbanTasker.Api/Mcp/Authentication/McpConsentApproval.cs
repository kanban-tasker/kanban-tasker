using System.Globalization;
using KanbanTasker.Api.Mcp.Admission;
using KanbanTasker.Api.RateLimiting;
using System.Security.Claims;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>
/// Persists one explicitly approved connection. The host must supply a verified
/// browser identity after session-bound CSRF validation; input fields never establish it.
/// </summary>
public sealed class McpConsentApproval(
    McpAuthorizationTransactions transactions,
    DelegatedConsentPolicy policy,
    McpConsentGrantWriter writer,
    IOpenIddictApplicationManager clients,
    McpOAuthUserAdmission admission,
    IOptionsMonitor<McpOptions> options)
{
    public async Task<ClaimsPrincipal> ApproveAsync(string handle, string browserBinding,
        int verifiedProfileId, string verifiedSessionKey, IReadOnlyCollection<int> selectedWorkspaces,
        IReadOnlyCollection<string> selectedScopes, CancellationToken cancellationToken)
    {
        var request = await transactions.ReadAsync(handle, browserBinding, cancellationToken)
            ?? throw new DelegatedAccessDeniedException();
        var settings = options.CurrentValue;
        var application = await clients.FindByClientIdAsync(request.ClientId, cancellationToken)
            ?? throw new DelegatedAccessDeniedException();
        var permissions = await clients.GetPermissionsAsync(application, cancellationToken);
        var requested = request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var choices = McpConnectionConsent.Choices(requested, permissions, settings);
        ValidateSelection(request, selectedScopes, choices, settings);

        // The browser guard already verified this account/session. Bound the
        // approval before workspace/Billing work, not after that dependency cost.
        var admitted = await admission.AcquireAsync(verifiedProfileId, cancellationToken);
        if (admitted.Outcome != RateLimitOutcome.Granted)
        {
            throw new McpStorageCapacityException();
        }

        await policy.EnsureAllowedAsync(verifiedProfileId, selectedWorkspaces, cancellationToken);

        var binding = transactions.BindApproval(handle, browserBinding, verifiedProfileId, verifiedSessionKey);
        var authorizationId = await writer.CreateAsync(binding, request.ClientId, request.Resource,
            selectedScopes, selectedWorkspaces, cancellationToken) ?? throw new DelegatedAccessDeniedException();

        return CreatePrincipal(verifiedProfileId.ToString(CultureInfo.InvariantCulture), request, authorizationId, selectedScopes);
    }

    private static void ValidateSelection(McpStoredAuthorizationRequest request, IReadOnlyCollection<string> scopes,
        IReadOnlyCollection<string> choices, McpOptions settings)
    {
        if (!settings.Enabled || !settings.OAuthEnabled || request.Resource != settings.Resource ||
            !settings.ApprovedClientIds.Contains(request.ClientId, StringComparer.Ordinal) ||
            scopes.Count is 0 or > 5 || scopes.Distinct(StringComparer.Ordinal).Count() != scopes.Count ||
            !scopes.Any(DelegatedScopes.All.Contains) ||
            scopes.Any(scope => !choices.Contains(scope, StringComparer.Ordinal)))
        {
            throw new DelegatedAccessDeniedException();
        }
    }

    private static ClaimsPrincipal CreatePrincipal(string subject, McpStoredAuthorizationRequest request,
        string authorizationId, IReadOnlyCollection<string> scopes)
    {
        var identity = new ClaimsIdentity("McpConsent");
        identity.AddClaim(new Claim(OpenIddictConstants.Claims.Subject, subject)
            .SetDestinations(OpenIddictConstants.Destinations.AccessToken));
        var principal = new ClaimsPrincipal(identity);
        principal.SetAuthorizationId(authorizationId);
        principal.SetPresenters(request.ClientId);
        principal.SetResources(request.Resource);
        McpConnectionConsent.SetPermissions(principal,
            request.Scope.Split(' ').Contains(McpConnectionConsent.Scope, StringComparer.Ordinal), scopes);
        return principal;
    }
}
