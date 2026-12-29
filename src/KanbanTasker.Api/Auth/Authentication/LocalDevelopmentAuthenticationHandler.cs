using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class LocalDevelopmentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LocalDevelopment";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            return Task.FromResult(AuthenticateResult.Fail("Local development auth is disabled outside Development."));
        }

        var username = Request.Headers.TryGetValue("X-Kanban-Dev-User", out var header)
            ? header.ToString()
            : "local-dev@example.invalid";

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, "local-dev-user"),
            new Claim(ClaimTypes.Name, username),
            new Claim("preferred_username", username),
            new Claim("scp", "access_as_user")
        };

        if (Request.Headers.TryGetValue("X-Kanban-Dev-UserProfileId", out var userProfileId)
            && int.TryParse(userProfileId.ToString(), out var parsedUserProfileId)
            && parsedUserProfileId > 0)
        {
            claims.Add(new Claim("kt_uid", parsedUserProfileId.ToString()));
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
