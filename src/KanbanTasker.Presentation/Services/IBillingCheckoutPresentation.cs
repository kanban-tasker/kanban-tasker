using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Desktop checkout feedback and explicit recovery, owned by the return coordinator.</summary>
public interface IBillingCheckoutPresentation : IBillingCheckoutReturnCoordinator
{
    bool IsConfirmingCheckout { get; }
    string? PendingCheckoutMessage { get; }
    bool IsPendingCheckoutBannerDismissed { get; }
    void DismissPendingCheckoutBanner();
    bool CanCheckPaymentStatus { get; }
    TimeSpan PaymentStatusRetryAfter { get; }
    Task CheckPaymentStatusAsync(CancellationToken cancellationToken = default);
    event EventHandler? ConfirmationProgressChanged;
}
