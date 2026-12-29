using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>An independent browser binding; never a sign-in credential or app-session replacement.</summary>
public sealed class McpBrowserBinding(IHostEnvironment environment)
{
    public string CookieName => environment.IsDevelopment() ? "kanban_mcp_binding_dev" : "__Host-kanban_mcp_binding";

    public string? Read(HttpRequest request)
    {
        var value = request.Cookies[CookieName];
        return value is { Length: 43 } && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ? value : null;
    }

    public string GetOrCreate(HttpContext http)
    {
        var binding = Read(http.Request) ?? WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        http.Response.Cookies.Append(CookieName, binding, new CookieOptions
        {
            HttpOnly = true,
            Secure = !environment.IsDevelopment(),
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromMinutes(10),
            IsEssential = true
        });
        return binding;
    }
}
