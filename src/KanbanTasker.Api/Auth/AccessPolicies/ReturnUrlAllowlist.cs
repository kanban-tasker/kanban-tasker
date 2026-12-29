namespace KanbanTasker.Api.Auth;

public static class ReturnUrlAllowlist
{
    public static bool IsAllowed(
        string candidate,
        IEnumerable<string> configuredEntries,
        IEnumerable<string>? legacyNativeDestinations = null)
    {
        if (!TryParseSafeAbsoluteUri(candidate, out var candidateUri))
        {
            return false;
        }

        foreach (var entry in configuredEntries.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            if (TryReadLegacySchemeRoot(entry, out var legacyScheme) &&
                candidateUri.Scheme.Equals(legacyScheme, StringComparison.OrdinalIgnoreCase) &&
                legacyNativeDestinations?.Any(destination => IsExactDestination(candidateUri, destination)) == true)
            {
                return true;
            }

            if (!TryParseSafeAbsoluteUri(entry, out var allowedUri))
            {
                continue;
            }

            if (IsWebOriginMatch(candidateUri, allowedUri) || IsExactNativeDestination(candidateUri, allowedUri))
            {
                return true;
            }

            if (IsLegacyNativeSchemeRoot(allowedUri) &&
                legacyNativeDestinations?.Any(destination => IsExactDestination(candidateUri, destination)) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseSafeAbsoluteUri(string value, out Uri uri)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri!) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            uri = null!;
            return false;
        }

        return true;
    }

    private static bool IsWebOriginMatch(Uri candidate, Uri allowed)
    {
        if (!IsHttp(candidate) || !IsHttp(allowed) || !SameOrigin(candidate, allowed))
        {
            return false;
        }

        return NormalizePath(candidate.AbsolutePath).Equals(
            NormalizePath(allowed.AbsolutePath),
            StringComparison.Ordinal);
    }

    private static bool IsExactNativeDestination(Uri candidate, Uri allowed) =>
        !IsHttp(candidate) &&
        !IsHttp(allowed) &&
        !IsLegacyNativeSchemeRoot(allowed) &&
        SameDestination(candidate, allowed);

    private static bool IsExactDestination(Uri candidate, string destination) =>
        TryParseSafeAbsoluteUri(destination, out var allowed) && SameDestination(candidate, allowed);

    private static bool SameOrigin(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port;

    private static bool SameDestination(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port &&
        NormalizePath(left.AbsolutePath).Equals(NormalizePath(right.AbsolutePath), StringComparison.Ordinal);

    private static bool IsLegacyNativeSchemeRoot(Uri uri) =>
        !IsHttp(uri) &&
        string.IsNullOrEmpty(uri.Host) &&
        NormalizePath(uri.AbsolutePath) == "/";

    private static bool TryReadLegacySchemeRoot(string value, out string scheme)
    {
        var trimmed = value.Trim();
        if (trimmed.EndsWith("://", StringComparison.Ordinal) &&
            Uri.CheckSchemeName(trimmed[..^3]))
        {
            scheme = trimmed[..^3];
            return true;
        }

        scheme = string.Empty;
        return false;
    }

    private static bool IsHttp(Uri uri) =>
        uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string path)
    {
        var normalized = string.IsNullOrWhiteSpace(path) ? "/" : path;
        return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
    }
}
