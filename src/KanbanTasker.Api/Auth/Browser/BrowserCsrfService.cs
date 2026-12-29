using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class BrowserCsrfService(IOptions<BrowserSessionOptions> options)
{
    public BrowserCsrfGrant Issue(string sessionKey, DateTimeOffset sessionExpiresAt)
    {
        var expiresAt = Min(
            DateTimeOffset.UtcNow.AddHours(Math.Clamp(options.Value.CsrfHours, 1, 24)),
            sessionExpiresAt);
        var expiry = expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
        var signature = Sign(sessionKey, expiry, nonce);
        return new BrowserCsrfGrant($"v1.{expiry}.{nonce}.{signature}", expiresAt);
    }

    public bool Validate(string token, string sessionKey, DateTimeOffset now)
    {
        var parts = token.Split('.', StringSplitOptions.None);
        if (parts.Length != 4 || parts[0] != "v1" ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expiry) ||
            expiry <= now.ToUnixTimeSeconds())
        {
            return false;
        }

        byte[] actual;
        byte[] expected;
        try
        {
            actual = WebEncoders.Base64UrlDecode(parts[3]);
            expected = WebEncoders.Base64UrlDecode(Sign(sessionKey, parts[1], parts[2]));
        }
        catch (FormatException)
        {
            return false;
        }

        return actual.Length == expected.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private string Sign(string sessionKey, string expiry, string nonce)
    {
        var key = options.Value.CsrfSigningKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("Authentication:BrowserSessions:CsrfSigningKey is required.");
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
        return WebEncoders.Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{sessionKey}.{expiry}.{nonce}")));
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;
}

public sealed record BrowserCsrfGrant(string Token, DateTimeOffset ExpiresAt);
