using System;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Configuration;

internal static class IndependentSettingsScope
{
    // Use the same origin scope for the session, workspace selection, checkout
    // attempts and migration choices. Legacy unscoped OIDC state has no trustworthy
    // issuer and must not be imported. The local SQLite file and backups stay put.
    internal static string GetProviderScope(IConfiguration config)
    {
        // Keep dormant server sessions and checkout state in their original scope.
        if (!config.GetValue("CloudWorkspace:Enabled", true)) return "LocalOnly::";

        var mode = config["Authentication:Mode"] ?? "Oidc";
        var microsoft = config.GetValue<bool>("Authentication:Microsoft:Enabled");
        var google = config.GetValue<bool>("Authentication:Google:Enabled");
        var apple = config.GetValue<bool>("Authentication:AppleSignIn:Enabled");
        var oidc = mode.Equals("Oidc", StringComparison.OrdinalIgnoreCase) && !microsoft && !google && !apple;
        if (!oidc && (!mode.Equals("Providers", StringComparison.OrdinalIgnoreCase) || !(microsoft || google || apple)))
            throw new InvalidOperationException("Select Oidc or enable one or more Providers.");
        if (microsoft && (!Guid.TryParse(config["Graph:ClientId"], out var clientId) || clientId == Guid.Empty ||
            !(config["Backend:Scopes:0"]?.EndsWith("/access_as_user", StringComparison.Ordinal) ?? false)))
            throw new InvalidOperationException("Microsoft sign-in needs a desktop client ID and a delegated API scope.");
        if (!Uri.TryCreate(config["Backend:BaseUrl"], UriKind.Absolute, out var origin))
            throw new InvalidOperationException("Set the API origin in Backend:BaseUrl.");
        // Validate() also requires an exact canonical HTTPS or loopback origin.
        var server = System.Text.Encoding.UTF8.GetBytes(origin.GetLeftPart(UriPartial.Authority));
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(server));
        return (oidc ? "Oidc:" : "Providers:") + digest + "::";
    }
}
