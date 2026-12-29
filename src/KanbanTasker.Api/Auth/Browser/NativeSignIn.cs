using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using System.Security.Cryptography;
using System.Text;

namespace KanbanTasker.Api.Auth;

// Only registered on independent installations. Bind the single-use database
// code to a second S256 proof held by the native app across browser sign-in.
public sealed class NativeSignIn(IDataProtectionProvider provider)
{
    private static readonly Dictionary<string, string> Callbacks = new()
    {
        ["android"] = "boards-android://auth/callback",
        ["ios"] = "boards-apple://auth/callback",
        ["winui"] = "kanban-community://auth/callback"
    };

    private static bool Valid(string? s) => s is { Length: 43 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static IResult Start(string? platform, string? challenge, string? state)
    {
        if (platform is null || !Callbacks.ContainsKey(platform) || !Valid(challenge) || !Valid(state)) return Results.BadRequest();
        var properties = new AuthenticationProperties();
        properties.Items["client"] = platform;
        properties.Items["challenge"] = challenge;
        properties.Items["nativeState"] = state;
        return Results.Challenge(properties, [CommunitySignIn.Scheme]);
    }

    private ITimeLimitedDataProtector Protector(string platform, string challenge) =>
        provider.CreateProtector("NativeSignIn.v1", platform, challenge).ToTimeLimitedDataProtector();

    public string Redirect(string code, AuthenticationProperties properties)
    {
        var platform = properties.Items["client"]!;
        var ticket = Protector(platform, properties.Items["challenge"]!).Protect(code, TimeSpan.FromMinutes(5));
        return QueryHelpers.AddQueryString(Callbacks[platform], new Dictionary<string, string?>
        {
            ["ticket"] = ticket, ["state"] = properties.Items["nativeState"]
        });
    }

    public string Redeem(string platform, string proof)
    {
        if (proof is { Length: <= 2048 } && platform != null && Callbacks.ContainsKey(platform) &&
            proof.Split('.') is ["native", var ticket, var verifier] && Valid(verifier))
        {
            var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            try { return Protector(platform, challenge).Unprotect(ticket); }
            catch (CryptographicException) { }
        }
        throw new UnauthorizedAccessException("Invalid native sign-in.");
    }
}
