using System.Security.Cryptography;
using System.Text;

namespace KanbanTasker.Api.Auth;

/// <summary>Browser recovery survives session removal without exposing a bearer receipt to JavaScript.</summary>
public sealed class AccountDeletionReceiptCookieService(IHostEnvironment environment)
{
    public const string Path = "/api/v1/account/deletion/operations";

    private string Name(HttpRequest request)
    {
        // Cookies do not otherwise distinguish localhost ports. Separate local API
        // environments must not overwrite each other's only post-deletion receipt.
        var authority = request.Host.ToUriComponent().ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(environment.EnvironmentName + ":" + authority));
        var suffix = Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
        return (environment.IsDevelopment() ? "kanban_deletion_development-" : "__Secure-kanban_deletion-") + suffix;
    }

    public string? Read(HttpRequest request) => request.Cookies[Name(request)];

    public void Append(HttpResponse response, string receipt, DateTimeOffset acceptedAt)
    {
        response.Cookies.Append(Name(response.HttpContext.Request), receipt, new CookieOptions
        {
            HttpOnly = true,
            Secure = !environment.IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            Path = Path,
            Expires = acceptedAt.AddDays(7),
            IsEssential = true
        });
    }
}
