using KanbanTasker.Api.Controllers;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Routing;

namespace KanbanTasker.Api.Auth;

// The hosted deployment keeps its existing registrations and route selection.
// On independent servers, operator SSO and end-user sign-in are separate decisions.
public sealed record IndependentSignIn(bool Oidc, bool Microsoft, bool Google, bool Apple)
    : IApplicationModelConvention
{
    public static IndependentSignIn Read(IConfiguration config, bool development)
    {
        var auth = config.GetSection("Authentication");
        var microsoft = auth.GetValue<bool>("Microsoft:Enabled");
        var google = auth.GetValue<bool>("Google:Enabled");
        var apple = auth.GetValue<bool>("AppleSignIn:Enabled");
        var any = microsoft || google || apple;
        var mode = auth["Mode"] ?? "Oidc";
        if (mode.Equals("Oidc", StringComparison.OrdinalIgnoreCase) && !any)
            return new(true, false, false, false);
        if (!mode.Equals("Providers", StringComparison.OrdinalIgnoreCase) || !any ||
            !string.IsNullOrWhiteSpace(auth["Oidc:Authority"]))
            throw new InvalidOperationException("Choose Oidc or Providers. Providers requires at least one explicit registration and no Oidc authority.");

        if (microsoft)
        {
            var tenant = config["AzureAd:TenantId"];
            if (!Guid.TryParse(config["AzureAd:ClientId"], out var clientId) || clientId == Guid.Empty ||
                !(tenant is "common" or "organizations" or "consumers" ||
                    Guid.TryParse(tenant, out var tenantId) && tenantId != Guid.Empty) ||
                !string.Equals(config["AzureAd:Instance"]?.TrimEnd('/'), "https://login.microsoftonline.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Configure AzureAd Instance, TenantId and the API ClientId for Microsoft sign-in.");
        }
        if (google)
        {
            var options = auth.GetSection("Google").Get<GoogleSignInOptions>()!;
            if (string.IsNullOrWhiteSpace(options.ServerClientId) ||
                !options.ServerClientId.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal))
                throw new InvalidOperationException("Configure the Google server client ID.");
            if (options.AllowedReturnUrls.Length > 0 || !string.IsNullOrEmpty(options.CallbackUrl) ||
                !string.IsNullOrEmpty(options.ServerClientSecret))
            {
                if (string.IsNullOrWhiteSpace(options.ServerClientSecret) ||
                    !WebAddress(options.CallbackUrl, development, "/api/v1/auth/google/callback") ||
                    options.AllowedReturnUrls.Length == 0 ||
                    options.AllowedReturnUrls.Any(url => url != "kanban-community://auth/google" && !WebAddress(url, development)))
                    throw new InvalidOperationException("Google browser sign-in requires a client secret, callback and exact allowed return URLs.");
            }
        }
        if (apple)
        {
            var options = auth.GetSection("AppleSignIn").Get<AppleSignInOptions>()!;
            if (new[] { options.TeamId, options.ClientId, options.KeyId, options.PrivateKey }.Any(string.IsNullOrWhiteSpace) ||
                !WebAddress(options.CallbackUrl, false, "/api/v1/auth/apple/callback") ||
                !WebAddress(options.DefaultReactReturnUrl, development) ||
                options.AllowedReturnUrlPrefixes.Length != 0 ||
                options.AllowedReturnUrls.Any(url => url is not ("kanban-community://auth/apple" or "kanban-community://auth/apple-link") &&
                    !WebAddress(url, development)) ||
                options.WinUiReturnUrl != "kanban-community://auth/apple")
                throw new InvalidOperationException("Apple sign-in requires operator credentials, an HTTPS callback and exact return URLs.");
        }
        return new(false, microsoft, google, apple);
    }

    private static bool WebAddress(string value, bool development, string? path = null) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || development && uri.IsLoopback && uri.Scheme == "http") &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment) && (path is null || uri.AbsolutePath == path);

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            var type = controller.ControllerType.AsType();
            if (type != typeof(AuthController) && type != typeof(BrowserAuthController)) continue;
            foreach (var action in controller.Actions.ToArray())
            {
                if (action.Attributes.OfType<HttpMethodAttribute>().Any(route => !Supports(route.Template)))
                    controller.Actions.Remove(action);
            }
        }
    }

    internal bool Supports(string? route)
    {
        var segments = (route ?? "").Split('/');
        return (Microsoft || !segments.Contains("microsoft")) &&
            (Google || !segments.Contains("google")) &&
            (Apple || !segments.Contains("apple"));
    }
}
