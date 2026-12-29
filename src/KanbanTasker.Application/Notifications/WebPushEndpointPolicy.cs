namespace KanbanTasker.Application.Notifications;

/// <summary>Pure endpoint syntax policy. Public DNS and socket binding are enforced by the API transport.</summary>
public static class WebPushEndpointPolicy
{
    private static readonly string[] LocalSuffixes = ["localhost", "local", "localdomain", "internal", "home", "home.arpa", "lan", "onion", "test", "invalid", "example"];

    public static Uri RequireEndpoint(string? value)
    {
        if (!TryParse(value, out var endpoint))
            throw new ArgumentException("Web Push requires an unambiguous public HTTPS endpoint on port 443.");
        return endpoint!;
    }

    public static bool TryParse(string? value, out Uri? endpoint)
    {
        endpoint = null;
        if (value is not { Length: > 0 and <= 2048 } || value.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character == '\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.IsLoopback || Uri.CheckHostName(uri.Host) != UriHostNameType.Dns)
            return false;
        var host = uri.IdnHost;
        if (!ValidHost(host)) return false;
        // Reject escaped hosts, alternate numeric forms, padded ports and Unicode
        // authority aliases. Ordinary paths and opaque subscription queries are retained.
        var authorityStart = value.IndexOf("://", StringComparison.Ordinal) + 3;
        if (authorityStart < 3) return false;
        var authorityEnd = value.IndexOfAny(['/', '?', '#'], authorityStart);
        var authority = value[authorityStart..(authorityEnd < 0 ? value.Length : authorityEnd)];
        if (!authority.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            !authority.Equals(host + ":443", StringComparison.OrdinalIgnoreCase)) return false;
        endpoint = uri;
        return true;
    }

    private static bool ValidHost(string host)
    {
        var labels = host.Split('.');
        return host.Length <= 253 && labels.Length >= 2 && !labels[^1].All(char.IsAsciiDigit) &&
            labels.All(label => label.Length is > 0 and <= 63 && char.IsAsciiLetterOrDigit(label[0]) &&
                char.IsAsciiLetterOrDigit(label[^1]) && label.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')) &&
            !LocalSuffixes.Any(suffix => host.Equals(suffix, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
    }
}
