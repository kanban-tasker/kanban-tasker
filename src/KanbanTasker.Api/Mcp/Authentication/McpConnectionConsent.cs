using System.Security.Claims;
using KanbanTasker.Application.DelegatedAccess;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>The connection scope delegates the access decision to the picker. It grants no tool on its own.</summary>
internal static class McpConnectionConsent
{
    internal const string Scope = "kanban.connect";
    private const string ActionClaim = "kanban_mcp_action";
    private static readonly string[] Actions =
        [DelegatedScopes.Read, DelegatedScopes.CreateTask, DelegatedScopes.UpdateTask, DelegatedScopes.MoveTask];

    internal static string[] Choices(IEnumerable<string> requested, IEnumerable<string> permissions, McpOptions settings)
    {
        var connect = requested.Contains(Scope, StringComparer.Ordinal);
        var choices = Actions.Where(action =>
            (connect || requested.Contains(action, StringComparer.Ordinal)) &&
            McpAuthorizationRequestPolicy.IsEnabled(action, settings) &&
            permissions.Contains(OpenIddictConstants.Permissions.Prefixes.Scope + action, StringComparer.Ordinal));
        if (requested.Contains(OpenIddictConstants.Scopes.OfflineAccess, StringComparer.Ordinal) &&
            permissions.Contains(OpenIddictConstants.Permissions.GrantTypes.RefreshToken, StringComparer.Ordinal))
            choices = choices.Append(OpenIddictConstants.Scopes.OfflineAccess);
        return choices.ToArray();
    }

    internal static IEnumerable<string> EffectiveScopes(ClaimsPrincipal principal) =>
        principal.HasScope(Scope)
            ? principal.GetClaims(ActionClaim).Where(DelegatedScopes.All.Contains)
                .Concat(principal.GetScopes().Where(scope => scope is Scope or OpenIddictConstants.Scopes.OfflineAccess))
            : principal.GetScopes();

    internal static void SetPermissions(ClaimsPrincipal principal, bool connect, IReadOnlyCollection<string> approved)
    {
        if (!connect)
        {
            principal.SetScopes(approved);
            return;
        }

        principal.SetScopes(approved.Contains(OpenIddictConstants.Scopes.OfflineAccess)
            ? new[] { Scope, OpenIddictConstants.Scopes.OfflineAccess } : new[] { Scope });
        var identity = (ClaimsIdentity)principal.Identity!;
        foreach (var claim in identity.FindAll(ActionClaim).ToArray()) identity.RemoveClaim(claim);
        foreach (var action in approved.Where(DelegatedScopes.All.Contains))
            identity.AddClaim(new Claim(ActionClaim, action).SetDestinations(OpenIddictConstants.Destinations.AccessToken));
    }
}
