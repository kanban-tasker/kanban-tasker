using System.Globalization;

namespace KanbanTasker.Api.Mcp.Clients;

/// <summary>The native HTTP IP-loopback exception changes only the port, never the stored callback.</summary>
internal static class NativeRedirectPolicy
{
    internal static bool Matches(IReadOnlyCollection<string> registered, string requested)
    {
        if (registered.Count is < 1 or > 8 || requested.Length is < 1 or > 2048) return false;
        if (registered.Contains(requested, StringComparer.Ordinal)) return true;
        if (!TryHttpLoopback(requested, out var target)) return false;

        return registered.Any(candidate => TryHttpLoopback(candidate, out var source) &&
            source!.Host == target!.Host && source.AbsolutePath == target.AbsolutePath);
    }

    internal static bool IsHttpLoopback(string value) => TryHttpLoopback(value, out _);

    private static bool TryHttpLoopback(string value, out Uri? uri)
    {
        uri = null;
        if (!HasBoundedRawUri(value) || !Uri.TryCreate(value, UriKind.Absolute, out var parsed) || !IsHttpIpEndpoint(parsed) ||
            !HasCanonicalAuthorityAndPath(value, parsed)) return false;

        uri = parsed;
        return true;
    }

    private static bool HasBoundedRawUri(string value) => value is { Length: > 0 and <= 2048 } &&
        !value.Any(char.IsControl) && !value.Contains('*') && !value.Contains('\\');

    private static bool IsHttpIpEndpoint(Uri uri) => uri.Scheme == "http" && uri.Host is "127.0.0.1" or "[::1]" &&
        uri.Port is >= 1 and <= 65535 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    private static bool HasCanonicalAuthorityAndPath(string value, Uri uri)
    {
        var authority = "http://" + uri.Host;
        if (!value.StartsWith(authority, StringComparison.Ordinal)) return false;
        var suffix = value[authority.Length..];
        if (suffix.StartsWith(':'))
        {
            // Uri.AbsoluteUri drops an explicitly written default :80. Validate that
            // spelling directly while preserving OriginalString for storage and tokens.
            var port = ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
            if (!suffix.StartsWith(port + "/", StringComparison.Ordinal)) return false;
            suffix = suffix[port.Length..];
        }

        return suffix.StartsWith('/') && suffix == uri.AbsolutePath;
    }
}
