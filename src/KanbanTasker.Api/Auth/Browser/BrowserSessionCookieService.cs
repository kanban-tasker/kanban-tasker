using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class BrowserSessionCookieService(
    IHostEnvironment environment,
    IOptions<BrowserSessionOptions> options)
{
    public string CookieName => environment.IsDevelopment()
        ? options.Value.DevelopmentCookieName
        : options.Value.ProductionCookieName;

    public string? Read(HttpRequest request) => request.Cookies[CookieName];

    public void Append(HttpResponse response, string secret, DateTimeOffset expiresAt)
    {
        response.Cookies.Append(CookieName, secret, CreateOptions(expiresAt));
    }

    public void Expire(HttpResponse response)
    {
        response.Cookies.Delete(CookieName, CreateOptions(DateTimeOffset.UnixEpoch));
    }

    private CookieOptions CreateOptions(DateTimeOffset expiresAt) => new()
    {
        HttpOnly = true,
        Secure = !environment.IsDevelopment(),
        SameSite = SameSiteMode.Lax,
        Path = "/",
        Expires = expiresAt,
        IsEssential = true
    };
}
