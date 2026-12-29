using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using KanbanTasker.Api.Mcp.Clients;
using System.Text.Json;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Additional beta restrictions after framework client/redirect/PKCE validation.</summary>
public sealed class McpAuthorizationRequestPolicy(IOptionsMonitor<McpOptions> options,
    IOpenIddictApplicationManager applications, McpClientMetadataVerifier metadata)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>
{
    internal const string ExplicitConsentPrompt = "consent";

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateAuthorizationRequestContext context)
    {
        var settings = options.CurrentValue;
        var request = context.Request;
        var resources = request.GetResources();
        var scopes = request.GetScopes();

        if (request.ClientId is not { Length: > 0 and <= 400 } ||
            request.RedirectUri is not { Length: > 0 and <= 2048 } || request.State is { Length: > 1024 } ||
            request.Scope is not { Length: > 0 and <= 500 } ||
            request.ResponseMode is not (null or OpenIddictConstants.ResponseModes.Query) ||
            request.Prompt is not (null or "" or ExplicitConsentPrompt))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidRequest,
                "This integration requires an interactive code flow with an explicit callback and bounded parameters.");
            return;
        }

        if (!settings.ApprovedClientIds.Contains(request.ClientId, StringComparer.Ordinal) ||
            resources.Length != 1 || resources[0] != settings.Resource)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidRequest,
                "The client or resource is not available for this integration.");
            return;
        }

        var hasPicker = scopes.Contains(McpConnectionConsent.Scope);
        var validScopes = hasPicker
            ? scopes.All(scope => scope is McpConnectionConsent.Scope or OpenIddictConstants.Scopes.OfflineAccess)
            : scopes.Any(DelegatedScopes.All.Contains) && scopes.All(scope => IsEnabled(scope, settings));
        if (!validScopes)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidScope,
                "The requested permissions are not available for this integration.");
            return;
        }

        var verification = await VerifyReviewedClientAsync(request, settings, context.CancellationToken);
        if (verification == McpMetadataVerification.TemporarilyUnavailable)
        {
            context.Reject(OpenIddictConstants.Errors.TemporarilyUnavailable, "Client verification is temporarily unavailable. Retry the connection.");
        }
        else if (verification != McpMetadataVerification.Verified)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidRequest, "The reviewed client configuration is unavailable.");
        }
    }

    private async Task<McpMetadataVerification> VerifyReviewedClientAsync(OpenIddictRequest request, McpOptions settings, CancellationToken cancellationToken)
    {
        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken);
        if (application is null)
        {
            return McpMetadataVerification.Invalid;
        }

        var callbacks = await applications.GetRedirectUrisAsync(application, cancellationToken);
        // Native IP-loopback port handling remains framework-owned. Cursor's named
        // localhost exception must match the explicitly registered port/path exactly.
        if (new Uri(request.RedirectUri!).Host == "localhost" && !callbacks.Contains(request.RedirectUri!, StringComparer.Ordinal))
        {
            return McpMetadataVerification.Invalid;
        }

        if (!Uri.TryCreate(request.ClientId, UriKind.Absolute, out var clientUri) || clientUri.Scheme is not ("http" or "https"))
        {
            return McpMetadataVerification.Verified;
        }

        var properties = await applications.GetPropertiesAsync(application, cancellationToken);
        if (!properties.TryGetValue(McpClientMetadataVerifier.HashProperty, out var hash) || hash.ValueKind != JsonValueKind.String)
        {
            return McpMetadataVerification.Invalid;
        }

        var permissions = await applications.GetPermissionsAsync(application, cancellationToken);
        var registration = new ReviewedMcpClient(request.ClientId!,
            await applications.GetDisplayNameAsync(application, cancellationToken) ?? string.Empty, settings.Resource,
            callbacks.ToArray(), [], permissions.Contains(OpenIddictConstants.Permissions.GrantTypes.RefreshToken),
            await applications.HasApplicationTypeAsync(application, OpenIddictConstants.ApplicationTypes.Native, cancellationToken));

        return await metadata.VerifyAsync(registration, hash.GetString()!, cancellationToken);
    }

    internal static bool IsEnabled(string scope, McpOptions settings)
    {
        return scope is DelegatedScopes.Read or OpenIddictConstants.Scopes.OfflineAccess ||
               (DelegatedScopes.All.Contains(scope) && settings.EnabledWriteScopes.Contains(scope, StringComparer.Ordinal));
    }
}
