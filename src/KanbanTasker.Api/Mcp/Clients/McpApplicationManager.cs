using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;

namespace KanbanTasker.Api.Mcp.Clients;

/// <summary>Optional MCP adapter for RFC 8252's HTTP IP-loopback port exception.</summary>
internal sealed class McpApplicationManager<TApplication>(
    IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<TApplication> store)
    : OpenIddictApplicationManager<TApplication>(cache, logger, options, store) where TApplication : class
{
    // Existing reviewed read-capable registrations may open the consent picker.
    // Each action still requires its original registration permission.
    public override ValueTask<bool> HasPermissionAsync(TApplication application, string permission,
        CancellationToken cancellationToken = default) =>
        base.HasPermissionAsync(application, permission == OpenIddictConstants.Permissions.Prefixes.Scope + McpConnectionConsent.Scope
            ? OpenIddictConstants.Permissions.Prefixes.Scope + DelegatedScopes.Read : permission, cancellationToken);

    public override async ValueTask<bool> ValidateRedirectUriAsync(TApplication application, string uri,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentException.ThrowIfNullOrEmpty(uri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!await HasApplicationTypeAsync(application, OpenIddictConstants.ApplicationTypes.Native, cancellationToken))
            return await base.ValidateRedirectUriAsync(application, uri, cancellationToken);

        // Never delegate native matching to the base manager: its default-port
        // exception also admits HTTPS loopback and named localhost callbacks.
        var callbacks = await GetRedirectUrisAsync(application, cancellationToken);
        return NativeRedirectPolicy.Matches(callbacks, uri);
    }
}
