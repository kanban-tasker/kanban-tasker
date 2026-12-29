using System;
using System.Collections.Generic;
using KanbanTasker.WinUI.Services.Auth;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Billing;

public enum BillingReturnFlow { Checkout, Portal }

public sealed record BillingReturnAttempt(string Id, int AccountId, long Generation,
    BillingReturnFlow Flow, BillingCheckoutReturnTarget Target, DateTimeOffset CreatedAt, string? SessionScope = null);

// App-scoped launch ownership. These are navigation correlations, never billing authority.
// Portal/checkout launch correlations and received, unconfirmed checkouts survive restart,
// bound to the durable sign-in scope. Billing results remain server-authoritative.
public sealed partial class BillingReturnAttemptStore(IBackendSessionService session, TimeProvider? clock = null,
    ISettingsService? settings = null, ILoggerService? logger = null)
{
    internal const string PortalSettingKey = "CloudWorkspace.PendingBillingPortalReturn";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    // Do not persist capability. A formerly billed server may now run unmetered.
    private ClientBillingAccountContext? _checkoutOwner;
    internal event EventHandler? CapabilityChanged;

    internal bool CanPresent(BillingReturnAttempt? attempt) =>
        !session.UsesServerSignIn || (attempt is not null &&
            System.Threading.Volatile.Read(ref _checkoutOwner) is { } owner &&
            owner.AccountId == attempt.AccountId && owner.AuthenticationGeneration == attempt.Generation);

    internal void RecordCapability(ClientBillingAccountContext owner, bool configured)
    {
        if (!session.UsesServerSignIn || owner.AccountId is not int accountId) return;
        var changed = false;
        session.CommitAccountState(accountId, owner.AuthenticationGeneration, () =>
        {
            var next = configured ? owner : null;
            changed = System.Threading.Interlocked.Exchange(ref _checkoutOwner, next) != next;
        });
        if (changed) CapabilityChanged?.Invoke(this, EventArgs.Empty);
    }
    private readonly Dictionary<string, BillingReturnAttempt> _attempts = new(StringComparer.Ordinal);
    private BillingReturnAttempt? _latestPortal;
    public BillingReturnAttempt? LatestPortal { get { lock (_sync) return _latestPortal; } }

    public BillingReturnAttempt Begin(BillingReturnFlow flow, BillingCheckoutReturnTarget target, ClientBillingAccountContext? account = null)
    {
        var generation = account?.AuthenticationGeneration ?? session.AuthenticationGeneration;
        var accountId = (account is null ? session.GetRememberedUser()?.Id : account.AccountId)
            ?? throw new InvalidOperationException("Sign in before opening billing.");
        var attempt = new BillingReturnAttempt(Guid.NewGuid().ToString("N"), accountId, generation, flow, target, _clock.GetUtcNow());
        lock (_sync)
        {
            foreach (var key in new List<string>(_attempts.Keys))
                if (!IsCurrent(_attempts[key])) _attempts.Remove(key);
            if (!IsCurrent(attempt)) throw new ClientBillingAccountChangedException("The cloud account changed before opening billing.");
            if (flow == BillingReturnFlow.Portal && settings is not null)
                attempt = PersistPortalIfAvailable(attempt);
            if (flow == BillingReturnFlow.Checkout && settings is not null)
                attempt = PersistCheckoutLaunchIfAvailable(attempt);
            _attempts.Add(attempt.Id, attempt);
            if (flow == BillingReturnFlow.Portal) _latestPortal = attempt;
        }
        return attempt;
    }

    public bool IsCurrent(BillingReturnAttempt attempt)
    {
        var current = false;
        try
        {
            session.CommitAccountState(attempt.AccountId, attempt.Generation,
                () => current = IsFresh(attempt) && (attempt.SessionScope is null ||
                    attempt.SessionScope == settings?.Get(ExternalAuthReturnCoordinator.FeedbackScopeSetting, string.Empty)));
            return current;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception)
        {
            logger?.Warn("Billing return ownership storage is unavailable.");
            return false;
        }
    }

    public BillingReturnAttempt? Resolve(string? id, BillingReturnFlow flow)
    {
        if (id is null) return null;
        lock (_sync)
        {
            if (_attempts.TryGetValue(id, out var attempt))
                return attempt.Flow == flow && IsCurrent(attempt) ? attempt : null;
            return flow == BillingReturnFlow.Checkout ? RestoreCheckoutLaunch(id) : RestorePortal(id, flow);
        }
    }

    private bool IsFresh(BillingReturnAttempt attempt)
    {
        var age = _clock.GetUtcNow() - attempt.CreatedAt;
        return age >= TimeSpan.Zero && age < TimeSpan.FromDays(1);
    }

    private BillingReturnAttempt? RestorePortal(string id, BillingReturnFlow flow)
    {
        if (flow != BillingReturnFlow.Portal || settings is null) return null;
        BillingReturnAttempt? saved;
        try { saved = settings.Get<BillingReturnAttempt?>(PortalSettingKey, null); }
        catch (Exception)
        {
            logger?.Warn("Billing portal recovery storage is unavailable.");
            return null;
        }
        if (saved is null || saved.Id != id || saved.Flow != flow ||
            saved.Target != BillingCheckoutReturnTarget.Settings || string.IsNullOrEmpty(saved.SessionScope)) return null;
        // AuthenticationGeneration is process-local. Rebind only after the durable
        // sign-in scope and account are verified together under the session fence.
        var restored = saved with { Generation = session.AuthenticationGeneration };
        if (!IsCurrent(restored)) return null;
        _attempts.Add(id, restored);
        _latestPortal = restored;
        return restored;
    }

    private BillingReturnAttempt PersistPortalIfAvailable(BillingReturnAttempt attempt)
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
                settings.Set(PortalSettingKey, scoped);
                persisted = scoped;
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            // Keep same-process ownership usable; never invent durable ownership
            // when its write failed. A cold return without verified storage is ignored.
            logger?.Warn("Billing portal recovery could not be saved.");
        }
        return persisted;
    }

    public static string AddToUrl(string url, BillingReturnAttempt attempt)
    {
        var fragment = url.IndexOf('#');
        var address = fragment < 0 ? url : url[..fragment];
        var suffix = fragment < 0 ? string.Empty : url[fragment..];
        var separator = address.EndsWith('?') || address.EndsWith('&') ? string.Empty
            : address.Contains('?') ? "&" : "?";
        return address + separator + "billingAttempt=" + attempt.Id + suffix;
    }
}
