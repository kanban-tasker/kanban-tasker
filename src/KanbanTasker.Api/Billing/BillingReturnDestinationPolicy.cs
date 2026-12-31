using System.Text.RegularExpressions;

namespace KanbanTasker.Api.Billing;

public static class BillingReturnDestinationPolicy
{
    private static readonly Dictionary<string, string> QueryValues = new(StringComparer.Ordinal)
    {
        ["checkout"] = "^(success|cancel)$", ["result"] = "^(success|cancel)$",
        ["provider"] = "^(stripe|paypal)$", ["kind"] = "^(subscription|topup)$",
        ["billing_portal"] = "^return$", ["return_to"] = "^(settings|ai_assistant)$",
        ["billingAttempt"] = "^[a-f0-9]{32}$",
        ["session_id"] = @"^(\{CHECKOUT_SESSION_ID\}|[A-Za-z0-9_-]{1,255})$"
    };

    public static bool IsApproved(string? value, IEnumerable<string> destinations)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 2048 ||
            value.Any(char.IsWhiteSpace) || value.Contains('\\') || value.Contains('#')) return false;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || !string.IsNullOrEmpty(url.UserInfo)) return false;
        if (url.Scheme is not ("https" or "http" or PackageDefaults.Scheme or PackageDefaults.Staging)) return false;
        if (url.Scheme == "http" && url.Host is not ("localhost" or "127.0.0.1" or "[::1]")) return false;
        var rawBase = value.Split('?')[0];
        if (rawBase.Contains('%') || Regex.IsMatch(rawBase, @"/\.{1,2}(/|$)", RegexOptions.None, TimeSpan.FromSeconds(1))) return false;
        if (!destinations.Any(destination => Uri.TryCreate(destination, UriKind.Absolute, out var allowed) &&
            string.IsNullOrEmpty(allowed.Query) && string.IsNullOrEmpty(allowed.Fragment) &&
            string.IsNullOrEmpty(allowed.UserInfo) && allowed.Scheme == url.Scheme &&
            allowed.IdnHost == url.IdnHost && allowed.Port == url.Port &&
            allowed.AbsolutePath == url.AbsolutePath)) return false;
        return ValidQuery(value);
    }

    private static bool ValidQuery(string value)
    {
        var queryIndex = value.IndexOf('?');
        if (queryIndex < 0 || queryIndex == value.Length - 1) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in value[(queryIndex + 1)..].Split('&'))
        {
            var index = part.IndexOf('=');
            if (index < 1) return false;
            var key = part[..index];
            var raw = part[(index + 1)..];
            if (!seen.Add(key) || !QueryValues.TryGetValue(key, out var pattern) ||
                Regex.IsMatch(raw, "%(?![0-9a-fA-F]{2})", RegexOptions.None, TimeSpan.FromSeconds(1))) return false;
            var decoded = Uri.UnescapeDataString(raw);
            if (decoded.Any(c => c < 33 || c > 126) || !Regex.IsMatch(decoded, pattern, RegexOptions.None, TimeSpan.FromSeconds(1))) return false;
        }
        return true;
    }
}
