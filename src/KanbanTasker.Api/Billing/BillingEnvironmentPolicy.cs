namespace KanbanTasker.Api.Billing;

public static class BillingEnvironmentPolicy
{
    public static bool IsAllowed(string environmentName, BillingOptions options, string? trustedOrigin = null)
    {
        if (!options.Enabled) return true;
        var dev = environmentName.Equals("Development", StringComparison.OrdinalIgnoreCase)
            || environmentName.Equals("Testing", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var address) ||
            address.UserInfo.Length != 0 ||
            !string.Equals(options.BaseUrl.TrimEnd('/'), address.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase) ||
            (address.Scheme != "https" && !(dev && address.IsLoopback && address.Scheme == "http")))
            return false;
        if (!string.IsNullOrWhiteSpace(options.TokenUrl) &&
            !string.Equals(options.TokenUrl, new Uri(address, "/oauth/token").AbsoluteUri, StringComparison.Ordinal))
            return false;
        return dev && address.IsLoopback || (!string.IsNullOrWhiteSpace(trustedOrigin)
            && string.Equals(trustedOrigin.TrimEnd('/'), address.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
    }

    public static bool AreReturnDestinationsAllowed(string environmentName, BillingOptions options) =>
        !options.Enabled ||
        (string.Equals(environmentName, options.ReturnEnvironment, StringComparison.OrdinalIgnoreCase)
         && options.ApprovedReturnDestinations.Length > 0);

}
