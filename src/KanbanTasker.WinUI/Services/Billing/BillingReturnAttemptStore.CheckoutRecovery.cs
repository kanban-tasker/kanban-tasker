using System;
using System.Collections.Generic;
using System.Linq;
using KanbanTasker.WinUI.Services.Auth;

namespace KanbanTasker.WinUI.Services.Billing;

// Recovery metadata only. A restored entry must still be verified by the backend;
// it carries no credit amount, entitlement, or cached payment outcome.
public sealed record PendingBillingCheckout(BillingReturnAttempt Attempt,
    BillingCheckoutReturnRequest Request, DateTimeOffset RetryAt, bool Dismissed);

public sealed partial class BillingReturnAttemptStore
{
    internal const string CheckoutRecoverySettingKey = "CloudWorkspace.PendingBillingCheckouts";

    public void SavePendingCheckout(BillingReturnAttempt attempt, BillingCheckoutReturnRequest request,
        DateTimeOffset retryAt, bool dismissed)
    {
        if (settings is null) return;
        lock (_sync)
        {
            session.CommitAccountState(attempt.AccountId, attempt.Generation, () =>
            {
                if (!IsCurrent(attempt)) return;
                var scope = settings.Get(ExternalAuthReturnCoordinator.FeedbackScopeSetting, string.Empty);
                if (string.IsNullOrEmpty(scope))
                {
                    scope = Guid.NewGuid().ToString("N");
                    settings.Set(ExternalAuthReturnCoordinator.FeedbackScopeSetting, scope);
                }
                var item = new PendingBillingCheckout(attempt with { SessionScope = scope }, request, retryAt, dismissed);
                if (!IsValidCheckout(item)) return;
                var saved = ReadOwnedCheckouts().Where(value => value.Attempt.Id != attempt.Id).ToList();
                saved.Add(item);
                settings.Set(CheckoutRecoverySettingKey, saved.ToArray());
                // The received pending record now owns cooldown/recovery. Do not leave
                // a launch record that could resurrect verification after completion.
                RemoveCheckoutLaunch(attempt);
            });
        }
    }

    public IReadOnlyList<PendingBillingCheckout> RestorePendingCheckouts()
    {
        lock (_sync)
        {
            var saved = ReadOwnedCheckouts();
            foreach (var item in saved) _attempts[item.Attempt.Id] = item.Attempt;
            return saved;
        }
    }

    public void RemovePendingCheckout(BillingReturnAttempt attempt)
    {
        if (settings is null) return;
        lock (_sync)
        {
            session.CommitAccountState(attempt.AccountId, attempt.Generation, () =>
            {
                if (!IsCurrent(attempt)) return;
                settings.Set(CheckoutRecoverySettingKey,
                    ReadOwnedCheckouts().Where(value => value.Attempt.Id != attempt.Id).ToArray());
                RemoveCheckoutLaunch(attempt);
            });
        }
    }

    private PendingBillingCheckout[] ReadOwnedCheckouts()
    {
        // Sign-out/new sign-in rotates FeedbackScopeSetting. Recovery survives a
        // process restart, not a replaced sign-in; writes prune invalidated owners.
        var saved = settings?.Get<PendingBillingCheckout[]?>(CheckoutRecoverySettingKey, null);
        if (saved is null) return [];
        return saved.Where(IsValidCheckout)
            .Select(item => item with { Attempt = item.Attempt with { Generation = session.AuthenticationGeneration } })
            .Where(item => IsCurrent(item.Attempt))
            .DistinctBy(item => item.Attempt.Id).ToArray();
    }

    private static bool IsValidCheckout(PendingBillingCheckout? item) =>
        item?.Attempt is { Flow: BillingReturnFlow.Checkout, SessionScope.Length: > 0 } attempt
        && item.Request is { Kind: BillingCheckoutReturnKind.CheckoutSuccess } request
        && request.AttemptId == attempt.Id && request.ReturnTarget == attempt.Target
        && Guid.TryParseExact(attempt.Id, "N", out var id) && id.ToString("N") == attempt.Id
        && Enum.IsDefined(attempt.Target)
        && !string.IsNullOrWhiteSpace(request.Provider)
        && !string.IsNullOrWhiteSpace(request.ProviderSessionId);
}
