using System;
using System.Linq;
using KanbanTasker.WinUI.Services.Auth;

namespace KanbanTasker.WinUI.Services.Billing;

public sealed partial class BillingReturnAttemptStore
{
    internal const string CheckoutLaunchSettingKey = "CloudWorkspace.BillingCheckoutLaunches";

    private BillingReturnAttempt PersistCheckoutLaunchIfAvailable(BillingReturnAttempt attempt)
    {
        var persisted = attempt;
        try
        {
            session.CommitAccountState(attempt.AccountId, attempt.Generation, () =>
            {
                var scope = settings!.Get(ExternalAuthReturnCoordinator.FeedbackScopeSetting, string.Empty);
                if (string.IsNullOrEmpty(scope))
                {
                    scope = Guid.NewGuid().ToString("N");
                    settings.Set(ExternalAuthReturnCoordinator.FeedbackScopeSetting, scope);
                }
                var scoped = attempt with { SessionScope = scope };
                settings.Set(CheckoutLaunchSettingKey, ReadOwnedCheckoutLaunches().Append(scoped).ToArray());
                persisted = scoped;
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { logger?.Warn("Checkout launch recovery could not be saved."); }
        // A failed write retains same-process ownership only, never invented cold ownership.
        return persisted;
    }

    private BillingReturnAttempt? RestoreCheckoutLaunch(string id)
    {
        try
        {
            var saved = ReadOwnedCheckoutLaunches().FirstOrDefault(attempt => attempt.Id == id);
            if (saved is not null) _attempts[id] = saved;
            return saved;
        }
        catch (Exception)
        {
            logger?.Warn("Checkout launch recovery is unavailable.");
            return null;
        }
    }

    internal void RemoveCheckoutLaunch(BillingReturnAttempt attempt)
    {
        if (settings is null) return;
        lock (_sync)
        {
            session.CommitAccountState(attempt.AccountId, attempt.Generation, () =>
            {
                if (!IsCurrent(attempt)) return;
                settings.Set(CheckoutLaunchSettingKey,
                    ReadOwnedCheckoutLaunches().Where(saved => saved.Id != attempt.Id).ToArray());
            });
        }
    }

    private BillingReturnAttempt[] ReadOwnedCheckoutLaunches()
    {
        var saved = settings?.Get<BillingReturnAttempt[]?>(CheckoutLaunchSettingKey, null);
        if (saved is null) return [];
        return saved.Where(attempt => attempt is { Flow: BillingReturnFlow.Checkout, SessionScope.Length: > 0 }
                && Enum.IsDefined(attempt.Target)
                && Guid.TryParseExact(attempt.Id, "N", out var id) && id.ToString("N") == attempt.Id)
            .Select(attempt => attempt with { Generation = session.AuthenticationGeneration })
            .Where(IsCurrent).DistinctBy(attempt => attempt.Id).ToArray();
    }
}
