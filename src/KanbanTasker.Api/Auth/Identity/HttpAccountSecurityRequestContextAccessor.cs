using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Application.Security;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class HttpAccountSecurityRequestContextAccessor(
    IHttpContextAccessor httpContextAccessor,
    IOptionsMonitor<AccountSecurityAuditOptions> options) : IAccountSecurityRequestContextAccessor
{
    private const int HashLength = 64;

    public AccountSecurityRequestContext Capture(string? clientKind = null, string? deviceName = null)
    {
        if (!options.CurrentValue.Enabled)
        {
            return AccountSecurityRequestContext.Empty;
        }

        var context = httpContextAccessor.HttpContext;
        var resolvedClientKind = string.IsNullOrWhiteSpace(clientKind)
            ? ReadHeader(context, "X-Kanban-Client-Kind")
            : clientKind;
        var resolvedDeviceName = string.IsNullOrWhiteSpace(deviceName)
            ? ReadHeader(context, "X-Kanban-Device-Name")
            : deviceName;
        var userAgent = context?.Request.Headers.UserAgent.ToString() ?? string.Empty;
        var remoteIp = context?.Connection.RemoteIpAddress?.ToString() ?? string.Empty;

        return new AccountSecurityRequestContext(
            Trim(resolvedClientKind, 40),
            Trim(resolvedDeviceName, 160),
            Hash(remoteIp, options.CurrentValue.HashKey),
            Hash(userAgent, options.CurrentValue.HashKey));
    }

    private static string ReadHeader(HttpContext? context, string name) =>
        context?.Request.Headers.TryGetValue(name, out var values) == true
            ? values.ToString()
            : string.Empty;

    private static string Trim(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed[..Math.Min(trimmed.Length, maxLength)];
    }

    private static string Hash(string value, string hashKey)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var valueBytes = Encoding.UTF8.GetBytes(value.Trim());
        byte[] hashBytes;
        if (string.IsNullOrWhiteSpace(hashKey))
        {
            hashBytes = SHA256.HashData(valueBytes);
        }
        else
        {
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(hashKey));
            hashBytes = hmac.ComputeHash(valueBytes);
        }

        return Convert.ToHexString(hashBytes)[..HashLength].ToLowerInvariant();
    }
}
