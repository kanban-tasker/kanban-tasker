using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using System.Collections.Immutable;

namespace KanbanTasker.Api.Mcp.Authorization;

internal sealed record McpScopeChallenge(string Scopes, string ResourceMetadata);

/// <summary>Describes attainable permissions; it never authorizes tool execution.</summary>
public sealed class McpScopeUpgradePolicy(
    DelegatedAuthorizationService authorization,
    IOptionsMonitor<McpOptions> options,
    IOpenIddictApplicationManager? applications = null) : IDisposable
{
    private CancellationTokenSource? discoveryDeadline;
    private Task<Capabilities?>? discovery;

    public async Task<bool> CanDiscoverAsync(DelegatedExecutionContext context, string scope, CancellationToken token)
    {
        if (context.Scopes.Contains(Authentication.McpConnectionConsent.Scope)) return false;

        // One budget and registration lookup for the whole catalog, not one per tool.
        if (discovery is null)
        {
            discoveryDeadline = CreateDeadline(token);
            discovery = ReadSafelyAsync(context, workspaceId: null, discoveryDeadline.Token, token);
        }

        var capabilities = await discovery;
        token.ThrowIfCancellationRequested();
        return discoveryDeadline is { IsCancellationRequested: false } &&
               capabilities?.Scopes.Contains(scope, StringComparer.Ordinal) == true;
    }

    internal async Task<McpScopeChallenge?> ChallengeAsync(DelegatedExecutionContext context, string requiredScope,
        int workspaceId, CancellationToken token)
    {
        // A token already carrying this scope must retain the ordinary denial/execution path.
        if (context.Scopes.Contains(Authentication.McpConnectionConsent.Scope) || context.Scopes.Contains(requiredScope) || workspaceId <= 0) return null;
        using var deadline = CreateDeadline(token);
        var capabilities = await ReadSafelyAsync(context, workspaceId, deadline.Token, token);
        token.ThrowIfCancellationRequested();
        if (deadline.IsCancellationRequested) return null;
        if (capabilities?.Scopes.Contains(requiredScope, StringComparer.Ordinal) != true) return null;

        var scopes = string.Join(' ', capabilities.GrantedScopes
            .Where(scope => capabilities.Scopes.Contains(scope, StringComparer.Ordinal))
            .Append(DelegatedScopes.Read).Append(requiredScope).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return new(scopes, capabilities.Issuer.TrimEnd('/') + Authentication.McpProtocolSurface.ResourceMetadata);
    }

    private async Task<Capabilities?> ReadSafelyAsync(DelegatedExecutionContext context, int? workspaceId,
        CancellationToken deadline, CancellationToken request)
    {
        try
        {
            return await ReadAsync(context, workspaceId, deadline);
        }
        catch (Exception) when (!request.IsCancellationRequested)
        {
            // Unknown/dependency/eligibility failure is never evidence for a scope challenge.
            return null;
        }
    }

    private async Task<Capabilities?> ReadAsync(DelegatedExecutionContext context, int? workspaceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = options.CurrentValue;
        var resource = settings.Resource;
        var issuer = settings.Issuer;
        if (applications is null || !IsConfigured(settings, context)) return null;

        var grant = await authorization.AuthorizeAsync(context, DelegatedScopes.Read, workspaceId, token);
        token.ThrowIfCancellationRequested();
        if (!grant.WritesEnabled) return null;
        var permissions = await ReadPermissionsAsync(context.ClientId, resource, token);
        if (permissions is null) return null;

        // Metadata lookup must not preserve a grant/workspace/write switch that became invalid meanwhile.
        grant = await authorization.AuthorizeAsync(context, DelegatedScopes.Read, workspaceId, token);
        token.ThrowIfCancellationRequested();
        settings = options.CurrentValue;
        if (!StillAllowed(settings, context, grant, resource, issuer)) return null;

        var scopes = DelegatedScopes.All.Where(scope =>
            (scope == DelegatedScopes.Read || settings.EnabledWriteScopes.Contains(scope, StringComparer.Ordinal)) &&
            permissions.Value.Contains(OpenIddictConstants.Permissions.Prefixes.Scope + scope)).ToArray();
        return new(scopes, context.Scopes.Where(grant.Scopes.Contains).ToArray(), issuer);
    }

    private async Task<ImmutableArray<string>?> ReadPermissionsAsync(string clientId, string resource, CancellationToken token)
    {
        var application = await applications!.FindByClientIdAsync(clientId, token);
        token.ThrowIfCancellationRequested();
        if (application is null) return null;
        var permissions = await applications.GetPermissionsAsync(application, token);
        token.ThrowIfCancellationRequested();
        return CanRequestCode(permissions, resource) ? permissions : null;
    }

    private static bool StillAllowed(McpOptions settings, DelegatedExecutionContext context, DelegatedGrantSnapshot grant,
        string resource, string issuer) => grant.WritesEnabled && IsConfigured(settings, context) &&
            settings.Resource == resource && settings.Issuer == issuer;

    private static bool IsConfigured(McpOptions settings, DelegatedExecutionContext context) =>
        settings.Enabled && settings.OAuthEnabled && context.Resource == settings.Resource &&
        settings.ApprovedClientIds.Contains(context.ClientId, StringComparer.Ordinal);

    private static bool CanRequestCode(ImmutableArray<string> permissions, string resource) =>
        new[]
        {
            OpenIddictConstants.Permissions.Prefixes.Resource + resource,
            OpenIddictConstants.Permissions.Prefixes.Scope + DelegatedScopes.Read,
            OpenIddictConstants.Permissions.Endpoints.Authorization, OpenIddictConstants.Permissions.Endpoints.Token,
            OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode, OpenIddictConstants.Permissions.ResponseTypes.Code
        }.All(permissions.Contains);

    private static CancellationTokenSource CreateDeadline(CancellationToken token)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        return deadline;
    }

    public void Dispose() => discoveryDeadline?.Dispose();

    private sealed record Capabilities(string[] Scopes, string[] GrantedScopes, string Issuer);
}
