using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace KanbanTasker.Api.Auth;

public static class CommunitySignIn
{
    public const string Scheme = "CommunityOidc";

    public static void AddCommunitySignIn(this AuthenticationBuilder auth, IConfiguration config, bool development)
    {
        var section = config.GetSection("Authentication:Oidc");
        var authority = section["Authority"]?.TrimEnd('/');
        var origin = section["WebOrigin"];
        var api = section["ApiOrigin"];
        bool Trusted(string? value, bool originOnly) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == "https" || (development && uri.IsLoopback && uri.Scheme == "http")) &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Query.Length == 0 &&
            (!originOnly || value == uri.GetLeftPart(UriPartial.Authority));
        if (!Trusted(authority, false) || !Trusted(origin, true) || !Trusted(api, true) ||
            string.IsNullOrWhiteSpace(section["ClientId"]) ||
            !(config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []).Contains(origin))
            throw new InvalidOperationException("Configure OIDC Authority, ClientId, ApiOrigin and an allowed WebOrigin. HTTP is limited to Development loopback.");
        auth.AddOpenIdConnect(Scheme, options =>
        {
            options.Authority = authority;
            options.ClientId = section["ClientId"];
            options.ClientSecret = section["ClientSecret"];
            options.RequireHttpsMetadata = !authority!.StartsWith("http://", StringComparison.Ordinal);
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.Prompt = "login";
            options.MapInboundClaims = false;
            options.SaveTokens = false;
            options.CallbackPath = "/signin-oidc";
            options.Scope.Add("email");
            options.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                issuer == authority ? issuer : throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException();
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            if (development && api!.StartsWith("http://", StringComparison.Ordinal))
            {
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            }
            options.Events.OnRedirectToIdentityProvider = context =>
            {
                context.ProtocolMessage.RedirectUri = api! + options.CallbackPath;
                return Task.CompletedTask;
            };
            options.Events.OnTicketReceived = async context =>
            {
                context.HandleResponse();
                var principal = context.Principal!;
                var email = principal.FindFirst("email")?.Value;
                var subject = principal.FindFirst("sub")?.Value;
                if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) ||
                    !bool.TryParse(principal.FindFirst("email_verified")?.Value, out var verified) || !verified)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                var services = context.HttpContext.RequestServices;
                var token = context.HttpContext.RequestAborted;
                var identity = new VerifiedProviderIdentity("oidc", authority, subject, "", email, true,
                    principal.FindFirst("name")?.Value ?? email);
                try
                {
                    var auth = services.GetRequiredService<KanbanAuthService>();
                    var platform = context.Properties?.Items.TryGetValue("client", out var client) == true ? client! : "web";
                    var resolved = await auth.ResolveIdentityContextAsync(identity, platform, token);
                    if (platform != "web")
                    {
                        var code = await auth.CreateLoginCodeAsync(resolved.User.Id, platform, "OpenID Connect",
                            token, resolved.UserIdentityId);
                        context.Response.Headers.CacheControl = "no-store";
                        context.Response.Headers["Referrer-Policy"] = "no-referrer";
                        context.Response.Redirect(services.GetRequiredService<NativeSignIn>().Redirect(code, context.Properties!));
                        return;
                    }
                    var grant = await services.GetRequiredService<BrowserSessionService>()
                        .CreateAsync(resolved.User.Id, token, resolved.UserIdentityId);
                    services.GetRequiredService<BrowserSessionCookieService>().Append(context.Response, grant.Secret, grant.ExpiresAt);
                    context.Response.Redirect(origin!);
                }
                catch (EnvironmentAccessDeniedException)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                }
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
        });
    }
}
