using System.Net;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway
{
    // Startup validates ReturnEnvironment against the actual hosting environment.
    private bool IsAppleTestEnvironment => _options.Enabled &&
        string.Equals(_options.ReturnEnvironment, Environments.Staging, StringComparison.OrdinalIgnoreCase);

    private ApplePurchaseContext ValidateApplePurchaseContext(string accountId, ApplePurchaseContext context)
    {
        if (context.SandboxSubscriptionProducts is null) return context;
        if (!IsAppleTestEnvironment) return context with { SandboxSubscriptionProducts = null };

        // An invalid offer must not silently become the unrestricted legacy response.
        if (context.ResolutionVersion != 1 || context.RecoveryEnvironments is not ["sandbox"] ||
            !string.Equals(accountId, context.AccountScope, StringComparison.Ordinal) ||
            context.SandboxSubscriptionProducts.Any(id => string.IsNullOrWhiteSpace(id) || id != id.Trim()))
        {
            throw new BillingGatewayException(HttpStatusCode.BadGateway,
                "Invalid Apple purchase context",
                "Billing returned an invalid Sandbox subscription list.",
                null, null, "billing_invalid_response");
        }
        return context;
    }

    private void ValidateAppleResolution(string accountId, AppleTransactionResolution result)
    {
        if (!string.Equals(accountId, result.AccountScope, StringComparison.Ordinal)
            || result.Disposition == AppleTransactionResolution.HistoricalDeliveryAcknowledged && !IsExpiredCompletion(result)
            || result.Disposition == AppleTransactionResolution.SandboxTestDeclined &&
               (!IsAppleTestEnvironment || result.Environment != "sandbox" || !IsExpiredCompletion(result)))
        {
            throw new BillingGatewayException(HttpStatusCode.BadGateway,
                "Invalid Apple purchase status response",
                "Billing returned a resolution outside the current account or supported historical completion contract.",
                null, null, "billing_invalid_response");
        }
    }

    private static bool IsExpiredCompletion(AppleTransactionResolution result) =>
        result.Version == 1 && result.FinishAllowed && result.SubscriptionState == "expired"
        && result.ProductType == "Auto-Renewable Subscription" && result.Environment is "sandbox" or "production"
        && !string.IsNullOrWhiteSpace(result.TransactionId) && !string.IsNullOrWhiteSpace(result.ProductId);
}
