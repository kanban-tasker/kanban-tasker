namespace KanbanTasker.Application.Billing;

public sealed class BillingFeatureDeniedException(
    string featureKey,
    string message,
    string billingState = "limited",
    Exception? innerException = null) : InvalidOperationException(message, innerException)
{
    public string FeatureKey { get; } = featureKey;

    public string BillingState { get; } = billingState;
}
