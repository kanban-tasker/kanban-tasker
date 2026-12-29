namespace KanbanTasker.Api.Billing;

public sealed class BillingCheckoutReturnOptions
{
    public const string SectionName = "BillingCheckoutReturn";

    internal string? TrustedScheme { get; set; }
    public string ProtocolScheme { get; set; } = "kanban-community";
}

public static class BillingCheckoutReturnEnvironmentPolicy
{
    internal static bool IsCustomScheme(string scheme) =>
        System.Text.RegularExpressions.Regex.IsMatch(scheme, @"\A[a-z][a-z0-9+.-]{1,62}\z") &&
        scheme is not ("javascript" or "data" or "file" or "http" or "https" or "vbscript" or "blob" or "about");

    private static readonly IReadOnlyDictionary<string, string> RequiredProtocolSchemes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Development"] = "kanban-community",
            ["Staging"] = "kanban-community-staging",
            ["Production"] = "kanban-community"
        };

    public static bool IsAllowed(string environmentName, BillingCheckoutReturnOptions options, string? trustedScheme = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentName);
        ArgumentNullException.ThrowIfNull(options);

        if (trustedScheme != null)
            return trustedScheme == options.ProtocolScheme && IsCustomScheme(trustedScheme)
                && (!trustedScheme.EndsWith("-local-acceptance", StringComparison.Ordinal) || environmentName == "Development");

        if (!BillingCheckoutReturnLink.IsSupportedProtocol(options.ProtocolScheme))
        {
            return false;
        }

        if (options.ProtocolScheme == "kanban-community-local-acceptance")
        {
            return environmentName.Equals("Development", StringComparison.OrdinalIgnoreCase);
        }

        return !RequiredProtocolSchemes.TryGetValue(environmentName, out var requiredScheme)
            || string.Equals(options.ProtocolScheme, requiredScheme, StringComparison.Ordinal);
    }
}

public static class BillingCheckoutReturnLink
{
    private static readonly HashSet<string> SupportedProtocolSchemes =
        new(StringComparer.Ordinal)
        {
            "kanban-community",
            "kanban-community-staging",
            "kanban-community-local-acceptance"
        };

    public static string Create(
        string protocolScheme,
        bool isCancel,
        string? provider,
        string? sessionId,
        string returnTarget,
        string? billingAttempt = null, string? trustedScheme = null)
    {
        ValidateProtocol(protocolScheme, trustedScheme);
        var returnTargetQuery = $"return_to={Uri.EscapeDataString(returnTarget)}" + CorrelationQuery(billingAttempt);
        return isCancel || string.IsNullOrWhiteSpace(sessionId)
            ? $"{protocolScheme}://billing/checkout/cancel?{returnTargetQuery}"
            : $"{protocolScheme}://billing/checkout/success?provider={Uri.EscapeDataString(string.IsNullOrWhiteSpace(provider) ? "stripe" : provider)}&session_id={Uri.EscapeDataString(sessionId)}&{returnTargetQuery}";
    }

    public static string CreatePortal(string protocolScheme, string? billingAttempt, string? trustedScheme = null)
    {
        ValidateProtocol(protocolScheme, trustedScheme);
        return $"{protocolScheme}://billing/portal/return?return_to=settings" + CorrelationQuery(billingAttempt);
    }

    internal static bool IsSupportedProtocol(string protocolScheme) =>
        SupportedProtocolSchemes.Contains(protocolScheme);

    private static void ValidateProtocol(string protocolScheme, string? trustedScheme)
    {
        if (!IsSupportedProtocol(protocolScheme) && !(protocolScheme == trustedScheme && BillingCheckoutReturnEnvironmentPolicy.IsCustomScheme(protocolScheme)))
            throw new InvalidOperationException("The Billing return protocol is not supported.");
    }

    private static string CorrelationQuery(string? billingAttempt)
    {
        if (billingAttempt is null) return string.Empty;
        if (!Guid.TryParseExact(billingAttempt, "N", out var attempt) || attempt.ToString("N") != billingAttempt)
            throw new ArgumentException("Invalid billing return correlation.", nameof(billingAttempt));
        return $"&billingAttempt={billingAttempt}";
    }
}
