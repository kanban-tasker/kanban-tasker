using KanbanTasker.Shared.Enums;

namespace KanbanTasker.WinUI.Services.Billing;

public sealed record BillingCheckoutReturnRequest(
    BillingCheckoutReturnKind Kind,
    string? Provider = null,
    string? ProviderSessionId = null,
    BillingCheckoutReturnTarget ReturnTarget = BillingCheckoutReturnTarget.Settings,
    string? AttemptId = null);
