using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KanbanTasker.Application.DelegatedAccess;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Clients;

/// <summary>Operator-reviewed public-client registration, never an anonymous registration endpoint.</summary>
public sealed record ReviewedMcpClient(string ClientId, string DisplayName, string Resource,
    string[] RedirectUris, string[] Scopes, bool AllowRefresh = false, bool NativeLoopback = false)
{
    public static ReviewedMcpClient Parse(byte[] content, string expectedSha256, bool allowDevelopmentLoopback)
    {
        if (content.Length is 0 or > 16384 || expectedSha256.Length != 64 ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(content)), expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A bounded manifest with its exact reviewed SHA-256 is required.");
        }

        using var document = JsonDocument.Parse(content, new() { MaxDepth = 8 });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            document.RootElement.EnumerateObject().GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() != 1))
        {
            throw new ArgumentException("Client registration must be an unambiguous JSON object.");
        }

        var client = JsonSerializer.Deserialize<ReviewedMcpClient>(content, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 8,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new ArgumentException("A client registration is required.");
        client.Validate(allowDevelopmentLoopback);

        return client;
    }

    private void Validate(bool development)
    {
        if (string.IsNullOrWhiteSpace(ClientId) || ClientId.Length > 400 || ClientId.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Length > 120 || DisplayName.Any(char.IsControl) ||
            !ValidEndpoint(Resource, development, out var resource) || resource!.AbsolutePath != "/mcp" ||
            RedirectUris is not { Length: >= 1 and <= 8 } ||
            RedirectUris.Distinct(StringComparer.Ordinal).Count() != RedirectUris.Length ||
            RedirectUris.Any(value => NativeLoopback ? !ValidNativeRedirect(value) : !ValidRedirect(value)) ||
            // The descriptor uses HashSet<Uri>; reject inventories it would collapse,
            // including raw-distinct default-port spellings, instead of rewriting them.
            RedirectUris.Select(value => new Uri(value)).Distinct().Count() != RedirectUris.Length ||
            (NativeLoopback && !RedirectUris.Any(NativeRedirectPolicy.IsHttpLoopback)) ||
            Scopes is not { Length: >= 1 and <= 4 } || Scopes.Any(scope => !DelegatedScopes.All.Contains(scope)) ||
            Scopes.Distinct(StringComparer.Ordinal).Count() != Scopes.Length)
        {
            throw new ArgumentException("The reviewed client, resource, exact callbacks or scopes are invalid.");
        }
    }

    private static bool ValidRedirect(string value)
    {
        // Cursor documents this exact desktop callback. This is not permission for
        // general localhost names, ports or paths, nor for server-side fetching.
        return value == "http://localhost:8787/callback" || ValidEndpoint(value, true, out _);
    }

    private static bool ValidNativeRedirect(string value)
    {
        return NativeRedirectPolicy.IsHttpLoopback(value) ||
            (ValidEndpoint(value, false, out var uri) && !uri!.IsLoopback &&
             !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase));
    }

    private static bool ValidEndpoint(string? value, bool loopback, out Uri? uri)
    {
        if (value is not { Length: > 0 and <= 2048 } || value.Any(char.IsControl) || value.Contains('*') ||
            !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.AbsoluteUri != value ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
        {
            uri = null;
            return false;
        }

        return uri.Scheme == "https" ||
            (loopback && uri.Scheme == "http" && uri.Host is "127.0.0.1" or "[::1]");
    }

    public OpenIddictApplicationDescriptor ToDescriptor()
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = ClientId,
            DisplayName = DisplayName,
            ClientType = OpenIddictConstants.ClientTypes.Public,
            ApplicationType = NativeLoopback ? OpenIddictConstants.ApplicationTypes.Native : OpenIddictConstants.ApplicationTypes.Web,
            ConsentType = OpenIddictConstants.ConsentTypes.Explicit
        };
        descriptor.RedirectUris.UnionWith(RedirectUris.Select(value => new Uri(value)));
        descriptor.Permissions.UnionWith([
            OpenIddictConstants.Permissions.Endpoints.Authorization,
            OpenIddictConstants.Permissions.Endpoints.Token,
            OpenIddictConstants.Permissions.Endpoints.Revocation,
            OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
            OpenIddictConstants.Permissions.ResponseTypes.Code,
            OpenIddictConstants.Permissions.Prefixes.Resource + Resource
        ]);
        if (AllowRefresh)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.RefreshToken);
        }

        descriptor.Permissions.UnionWith(Scopes.Select(scope => OpenIddictConstants.Permissions.Prefixes.Scope + scope));
        descriptor.Requirements.Add(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);

        return descriptor;
    }
}
