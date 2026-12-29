using Microsoft.Extensions.Configuration;
using System;

namespace KanbanTasker.WinUI.Services.Billing;

internal static class BillingReturnUrls
{
    // DesktopBridge returns are handled by the API. Web mode uses the validated
    // client origin unless the operator has supplied a specific destination.
    internal static string Resolve(IConfiguration config, string webBaseUrl,
        string key, string protocolDefault, string accountQuery = "")
    {
        if (!string.Equals(config["Billing:CheckoutReturnMode"], "Web", StringComparison.OrdinalIgnoreCase))
            return config["Billing:" + key] ?? protocolDefault;

        return config["Billing:Fallback" + key] ?? webBaseUrl.TrimEnd('/') + "/account" + accountQuery;
    }
}
