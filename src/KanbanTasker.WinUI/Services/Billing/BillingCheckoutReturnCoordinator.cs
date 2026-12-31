using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Api.Client;
using System.Net;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.Billing;

public sealed class BillingCheckoutReturnCoordinator : IBillingCheckoutPresentation
{
    private readonly IClientBillingService billingService;
    private readonly INavigationService navigationService;
    private readonly ILoggerService logger;
    private readonly Configuration.ClientEnvironmentOptions clientEnvironment;
    private readonly BillingReturnAttemptStore _returnAttempts;
    private readonly SessionFence _sessionFence;
    private readonly bool _independent;
    private readonly ConcurrentDictionary<Guid, (AccountContext Account, CancellationToken Token)> _confirmations = new();
    private readonly ConcurrentDictionary<(AccountContext Account, string? AttemptId), byte> _handledCheckouts = new();
    private readonly SemaphoreSlim _checkoutLock = new(1, 1);
    private readonly SemaphoreSlim _retryLock = new(1, 1);
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<AccountContext, PendingCheckout> _pendingCheckouts = new();
    private long _pendingSequence;
    private sealed record PendingCheckout(AccountContext Account, BillingCheckoutReturnRequest Request,
        string Message, DateTimeOffset RetryAt, long Sequence, bool BannerDismissed = false);
    private const string UnconfirmedMessage = "Payment hasn't been confirmed yet. No credits have been confirmed for this checkout. You can check payment status later.";

    public BillingCheckoutReturnCoordinator(
        IClientBillingService billingService,
        INavigationService navigationService,
        ILoggerService logger,
        Configuration.ClientEnvironmentOptions clientEnvironment,
        IBackendSessionService backendSessionService,
        BillingReturnAttemptStore? returnAttempts = null,
        TimeProvider? clock = null)
    {
        this.billingService = billingService;
        _independent = backendSessionService.UsesServerSignIn;
        this.navigationService = navigationService;
        this.logger = logger;
        this.clientEnvironment = clientEnvironment;
        _returnAttempts = returnAttempts ?? new(backendSessionService);
        _clock = clock ?? TimeProvider.System;
        _sessionFence = new(backendSessionService);
        _sessionFence.Changed += (_, _) => NotifyConfirmationProgressChanged();
        _returnAttempts.CapabilityChanged += (_, _) => NotifyConfirmationProgressChanged();
        RestorePendingCheckouts();
    }

    // Presentation only: never starts a request, navigates, or grants access.
    public bool IsConfirmingCheckout => _confirmations.Values.Any(work => IsCurrent(work.Account, work.Token));
    private PendingCheckout[] CurrentPendingCheckouts => _pendingCheckouts.Values
        .Where(pending => IsCurrent(pending.Account, default) && _returnAttempts.CanPresent(pending.Account.Attempt)).OrderBy(pending => pending.Sequence).ToArray();
    private PendingCheckout? CurrentPending => CurrentPendingCheckouts.FirstOrDefault();
    public string? PendingCheckoutMessage => CurrentPendingCheckouts is { Length: > 0 } pending
        ? pending[0].Message + (pending.Length > 1
            ? $" {pending.Length} checkouts await verification. Each check verifies one checkout." : string.Empty)
        : null;
    public bool IsPendingCheckoutBannerDismissed => CurrentPendingCheckouts is { Length: > 0 } pending
        && pending.All(item => item.BannerDismissed);
    public void DismissPendingCheckoutBanner()
    {
        var pending = CurrentPending;
        if (pending is null || IsConfirmingCheckout) return;
        // Hide presentation only; retain the owned attempt, cooldown and recovery action.
        foreach (var queued in CurrentPendingCheckouts)
        {
            var dismissed = queued with { BannerDismissed = true };
            if (_pendingCheckouts.TryUpdate(queued.Account, dismissed, queued)) PersistPending(dismissed);
        }
        NotifyConfirmationProgressChanged();
    }
    private DateTimeOffset RetryAt => CurrentPendingCheckouts.Select(p => p.RetryAt).DefaultIfEmpty().Max();
    public bool CanCheckPaymentStatus => !IsConfirmingCheckout && CurrentPending is not null
        && _clock.GetUtcNow() >= RetryAt;
    public TimeSpan PaymentStatusRetryAfter => RetryAt > _clock.GetUtcNow()
        ? RetryAt - _clock.GetUtcNow() : TimeSpan.Zero;
    public event EventHandler? ConfirmationProgressChanged;

    private void NotifyConfirmationProgressChanged() => ConfirmationProgressChanged?.Invoke(this, EventArgs.Empty);
    private readonly ConcurrentQueue<(Uri Uri, AccountContext Account, BillingCheckoutReturnKind Kind)> _pendingUris = new();
    private readonly SemaphoreSlim _portalRefreshLock = new(1, 1);
    private sealed record ReturnStatus(AccountContext Account, string Message);
    private ReturnStatus? _status;
    private bool _portalRefreshPending;
    private AccountContext _portalAccount;

    private readonly record struct AccountContext(int? Id, long Generation, BillingReturnAttempt? Attempt = null);

    private sealed class SessionFence
    {
        private readonly IBackendSessionService _session;
        private long _generation;
        public event EventHandler? Changed;

        public SessionFence(IBackendSessionService session)
        {
            _session = session;
            // Both services are app-scoped. Token refresh/linking preserves the account;
            // a new sign-in, even to the same account, invalidates old return work.
            session.SessionChanged += (_, e) =>
            {
                if (e.Reason is not (BackendSessionChangeReason.TokenRefreshed or BackendSessionChangeReason.IdentityChanged))
                {
                    Interlocked.Increment(ref _generation);
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            };
        }

        public AccountContext Capture()
        {
            var generation = Volatile.Read(ref _generation);
            return new(_session.GetRememberedUser()?.Id, generation);
        }
        public bool IsCurrent(AccountContext account) => account with { Attempt = null } == Capture();
    }

    private bool IsCurrent(AccountContext account, CancellationToken token) =>
        !token.IsCancellationRequested && _sessionFence.IsCurrent(account)
        && (account.Attempt is null || _returnAttempts.IsCurrent(account.Attempt));

    private void PublishStatus(AccountContext account, string message, BillingCheckoutReturnTarget target, CancellationToken token, bool refreshAccount = true)
    {
        if (!IsCurrent(account, token) || !_returnAttempts.CanPresent(account.Attempt)) return;
        Volatile.Write(ref _status, new ReturnStatus(account, message));
        if (IsCurrent(account, token)) NavigateAfterReturn(target, refreshAccount);
    }

    public void QueueActivationUri(Uri uri)
    {
        if (BillingCheckoutReturnParser.TryParse(uri, out var request, clientEnvironment.ProtocolScheme))
        {
            var account = _sessionFence.Capture();
            var flow = request.Kind == BillingCheckoutReturnKind.PortalReturn ? BillingReturnFlow.Portal : BillingReturnFlow.Checkout;
            var attempt = _returnAttempts.Resolve(request.AttemptId, flow);
            // Arrival-time identity cannot adopt an earlier account's browser operation.
            // Legacy/unrecognized returns remain parseable, but cannot trigger authenticated work.
            if (attempt is null || attempt.Target != request.ReturnTarget) return;
            _pendingUris.Enqueue((uri, account with { Attempt = attempt }, request.Kind));
        }
    }

    public void MarkPortalOpened()
    {
        var attempt = _returnAttempts.LatestPortal;
        if (attempt is null || !_returnAttempts.IsCurrent(attempt)) return;
        _portalAccount = _sessionFence.Capture() with { Attempt = attempt };
        _portalRefreshPending = true;
    }

    private async Task<bool> VerifyReturnCapabilityAsync(AccountContext account, CancellationToken token)
    {
        if (!_independent) return IsCurrent(account, token);
        if (account.Attempt is null || !IsCurrent(account, token)) return false;
        var owner = new ClientBillingAccountContext(account.Id, account.Attempt.Generation);
        try
        {
            var snapshot = await billingService.RefreshCloudAsync(true, token, owner);
            if (!IsCurrent(account, token)) return false;
            _returnAttempts.RecordCapability(owner, snapshot.IndependentCheckoutConfigured);
            return _returnAttempts.CanPresent(account.Attempt) && IsCurrent(account, token);
        }
        catch (Exception)
        {
            if (IsCurrent(account, token))
            {
                _returnAttempts.RecordCapability(owner, false);
                logger.Warn("Server checkout capability unavailable. Recovery is paused.");
            }
            return false;
        }
    }

    public async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        while (_pendingUris.TryDequeue(out var pending))
        {
            var account = pending.Account;
            if (!IsCurrent(account, cancellationToken) ||
                !BillingCheckoutReturnParser.TryParse(pending.Uri, out var request, clientEnvironment.ProtocolScheme))
            {
                continue;
            }

            if (account.Id is null)
            {
                PublishStatus(account, "Sign in to refresh your cloud billing status.", request.ReturnTarget, cancellationToken);
                continue;
            }
            if (!await VerifyReturnCapabilityAsync(account, cancellationToken))
            {
                // Preserve the first owned success for explicit recovery. A late
                // callback cannot overwrite a cooldown, dismissal or completed attempt.
                if (request.Kind == BillingCheckoutReturnKind.CheckoutSuccess
                    && !string.IsNullOrWhiteSpace(request.Provider)
                    && !string.IsNullOrWhiteSpace(request.ProviderSessionId)
                    && IsCurrent(account, cancellationToken)
                    && _handledCheckouts.TryAdd((account, request.AttemptId), 0))
                {
                    var deferred = new PendingCheckout(account, request, UnconfirmedMessage,
                        _clock.GetUtcNow(), Interlocked.Increment(ref _pendingSequence));
                    if (_pendingCheckouts.TryAdd(account, deferred)) PersistPending(deferred);
                }
                continue;
            }
            // A later browser return may follow payment of a previously unpaid checkout.
            // Only matching pending work may be retried, under the shared retry gate.
            var handled = request.Kind == BillingCheckoutReturnKind.CheckoutSuccess
                && !_handledCheckouts.TryAdd((account, request.AttemptId), 0);
            var confirmationId = handled ? null : BeginConfirmation(request, account, cancellationToken);
            using var cancellationRegistration = confirmationId is not null
                ? cancellationToken.Register(NotifyConfirmationProgressChanged) : default;
            try
            {
                if (handled) await RetryReturnedCheckoutAsync(request, account, cancellationToken);
                else await ProcessAsync(request, account, cancellationToken);
            }
            catch (Exception ex)
            {
                if (!IsCurrent(account, cancellationToken)) continue;
                logger.Error(ex, "Failed to process billing checkout return.");
                PublishStatus(account, $"Billing return could not be processed: {ex.Message}", request.ReturnTarget, cancellationToken);
            }
            finally
            {
                if (confirmationId is Guid id)
                {
                    _confirmations.TryRemove(id, out _);
                    NotifyConfirmationProgressChanged();
                }
            }
        }
    }

    public async Task CheckPaymentStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!await _retryLock.WaitAsync(0, cancellationToken)) return;
        try
        {
            await RetryPendingCheckoutAsync(CurrentPending, cancellationToken);
        }
        finally { _retryLock.Release(); }
    }

    private async Task RetryReturnedCheckoutAsync(BillingCheckoutReturnRequest request,
        AccountContext account, CancellationToken cancellationToken)
    {
        if (!await _retryLock.WaitAsync(0, cancellationToken)) return;
        try
        {
            if (!IsCurrent(account, cancellationToken) || IsConfirmingCheckout
                || !_pendingCheckouts.TryGetValue(account, out var pending)
                || pending.Request != request) return;
            // Honor persisted/global cooldown and dismissal without loading billing.
            if (!CanCheckPaymentStatus)
                NavigateAfterReturn(request.ReturnTarget, refreshAccount: false);
            else
                await RetryPendingCheckoutAsync(pending, cancellationToken, capabilityChecked: true);
        }
        finally { _retryLock.Release(); }
    }

    private async Task RetryPendingCheckoutAsync(PendingCheckout? pending, CancellationToken cancellationToken, bool capabilityChecked = false)
    {
        if (pending is null || !IsCurrent(pending.Account, cancellationToken) || !CanCheckPaymentStatus) return;
        if (!capabilityChecked && !await VerifyReturnCapabilityAsync(pending.Account, cancellationToken)) return;
        var id = BeginConfirmation(pending.Request, pending.Account, cancellationToken);
        using var registration = cancellationToken.Register(NotifyConfirmationProgressChanged);
        try
        {
            await ProcessCheckoutSuccessAsync(pending.Request, pending.Account, cancellationToken);
        }
        finally
        {
            if (id is Guid confirmationId) _confirmations.TryRemove(confirmationId, out _);
            NotifyConfirmationProgressChanged();
        }
    }

    private Guid? BeginConfirmation(BillingCheckoutReturnRequest request, AccountContext account, CancellationToken token)
    {
        if (request.Kind != BillingCheckoutReturnKind.CheckoutSuccess
            || string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.ProviderSessionId)) return null;
        var id = Guid.NewGuid();
        _confirmations[id] = (account, token);
        NotifyConfirmationProgressChanged();
        return id;
    }

    public string? ConsumeStatusMessage()
    {
        var status = Interlocked.Exchange(ref _status, null);
        return status is not null && IsCurrent(status.Account, default) && _returnAttempts.CanPresent(status.Account.Attempt) ? status.Message : null;
    }

    public async Task ProcessAppActivatedAsync(CancellationToken cancellationToken = default)
    {
        if (!_portalRefreshPending)
        {
            return;
        }

        // Protocol activation also raises window activation. Let the queued return
        // own that refresh; a later provider return after an earlier manual visit
        // must still refresh because billing may have changed in the meantime.
        if (_pendingUris.Any(p => p.Kind == BillingCheckoutReturnKind.PortalReturn
            && p.Account == _portalAccount)) return;

        await RefreshAfterPortalReturnAsync(_portalAccount, cancellationToken);
    }

    private async Task ProcessAsync(
        BillingCheckoutReturnRequest request,
        AccountContext account,
        CancellationToken cancellationToken)
    {
        if (!IsCurrent(account, cancellationToken)) return;
        switch (request.Kind)
        {
            case BillingCheckoutReturnKind.CheckoutSuccess:
                await ProcessCheckoutSuccessAsync(request, account, cancellationToken);
                break;
            case BillingCheckoutReturnKind.CheckoutCancel:
                UpdateRecovery(() => _returnAttempts.RemoveCheckoutLaunch(account.Attempt!));
                var message = request.ReturnTarget == BillingCheckoutReturnTarget.AiAssistant
                    ? "Checkout canceled. No credits were added."
                    : "Checkout canceled. No billing changes were made.";
                PublishStatus(account, message, request.ReturnTarget, cancellationToken);
                break;
            case BillingCheckoutReturnKind.PortalReturn:
                await RefreshAfterPortalReturnAsync(account, cancellationToken, requireFollowUp: true);
                break;
        }
    }

    private async Task RefreshAfterPortalReturnAsync(AccountContext account, CancellationToken cancellationToken, bool requireFollowUp = false)
    {
        // An explicit provider return can arrive after the activation refresh took
        // its snapshot. Await it and refresh again rather than discarding the URI.
        if (requireFollowUp)
            await _portalRefreshLock.WaitAsync(cancellationToken);
        else if (!await _portalRefreshLock.WaitAsync(0, cancellationToken))
        {
            return;
        }

        try
        {
            if (!IsCurrent(account, cancellationToken))
            {
                if (_portalRefreshPending && _portalAccount == account) _portalRefreshPending = false;
                return;
            }
            if (account.Id is null)
            {
                _portalRefreshPending = false;
                PublishStatus(account, "Sign in to refresh your cloud billing status.", BillingCheckoutReturnTarget.Settings, cancellationToken);
                return;
            }
            if (_portalAccount == account) _portalRefreshPending = false;
            if (!requireFollowUp && !await VerifyReturnCapabilityAsync(account, cancellationToken)) return;
            var owner = new ClientBillingAccountContext(account.Id, account.Attempt!.Generation);
            await billingService.SyncLifecycleAsync(cancellationToken, owner);
            if (!IsCurrent(account, cancellationToken)) return;
            var snapshot = await billingService.RefreshCloudAsync(true, cancellationToken, owner);
            PublishStatus(account, ResolvePortalReturnMessage(snapshot), BillingCheckoutReturnTarget.Settings, cancellationToken);
        }
        catch (Exception ex)
        {
            if (!IsCurrent(account, cancellationToken)) return;
            logger.Warn($"Billing portal return refresh failed: {ex.Message}");
            PublishStatus(account, "Billing changes may take a moment to appear. Use Refresh billing if this does not update soon.", BillingCheckoutReturnTarget.Settings, cancellationToken);
        }
        finally
        {
            _portalRefreshLock.Release();
        }
    }

    private static string ResolvePortalReturnMessage(ClientBillingSnapshot snapshot)
    {
        if (snapshot.State == ClientBillingState.Unavailable)
        {
            return "Billing changes may take a moment to appear. Use Refresh billing if this does not update soon.";
        }

        if (snapshot.HasWorkspaceAccess
            && snapshot.Status?.CancelAtPeriodEnd == true
            && snapshot.Status.CurrentPeriodEnd is DateTimeOffset cancelDate)
        {
            return $"Subscription cancellation scheduled. Cloud access remains active until {cancelDate.LocalDateTime:MMM d, yyyy}.";
        }

        return snapshot.HasWorkspaceAccess
            ? "Billing refreshed. Changes may take a moment to appear."
            : "Cloud access ended. Renew cloud access or save your cloud workspaces locally.";
    }

    private async Task ProcessCheckoutSuccessAsync(
        BillingCheckoutReturnRequest request,
        AccountContext account,
        CancellationToken cancellationToken)
    {
        if (!IsCurrent(account, cancellationToken)) return;
        if (string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.ProviderSessionId))
        {
            PublishStatus(account, "Checkout returned without enough information to finalize. Use Refresh billing in a moment.", request.ReturnTarget, cancellationToken);
            return;
        }

        await _checkoutLock.WaitAsync(cancellationToken);
        try
        {
            if (_clock.GetUtcNow() < RetryAt)
            {
                SetPending(account, request, UnconfirmedMessage, cancellationToken, RetryAt);
                return;
            }
            if (!IsCurrent(account, cancellationToken)) return;
            // Persist before I/O, so interruption cannot erase the recovery action or
            // allow repeated restarts to evade the retry window. Restoration itself never polls.
            PersistPending(new PendingCheckout(account, request, UnconfirmedMessage,
                _clock.GetUtcNow().AddSeconds(30), 0,
                _pendingCheckouts.TryGetValue(account, out var existing) && existing.BannerDismissed));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            BillingCheckoutFinalizeResponseDto response;
            try
            {
                // Bound the whole operation even if a dependency ignores cancellation.
                response = await billingService.FinalizeCheckoutAsync(request.Provider, request.ProviderSessionId,
                    timeout.Token, new ClientBillingAccountContext(account.Id, account.Attempt!.Generation))
                    .WaitAsync(TimeSpan.FromSeconds(15), _clock, cancellationToken);
            }
            finally { await timeout.CancelAsync(); }
            if (!IsCurrent(account, cancellationToken)) return;
            if (!response.Fulfilled)
            {
                SetPending(account, request, UnconfirmedMessage, cancellationToken);
                return;
            }
            _pendingCheckouts.TryRemove(account, out _);
            UpdateRecovery(() => _returnAttempts.RemovePendingCheckout(account.Attempt!));
            // The page's return refresh uses the newly cached snapshot, not a forced load.
            PublishStatus(account, ResolveCheckoutSuccessMessage(request.ReturnTarget, response), request.ReturnTarget,
                cancellationToken);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var delay = ex.RetryAfter is { } supplied && supplied > TimeSpan.Zero ? supplied : TimeSpan.FromSeconds(60);
            var now = _clock.GetUtcNow();
            var retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            SetPending(account, request, "Payment verification is temporarily rate-limited. Please wait before checking again. No payment result has been confirmed.", cancellationToken, retryAt);
        }
        catch (Exception ex)
        {
            if (!IsCurrent(account, cancellationToken)) return;
            logger.Error(ex, "Checkout verification did not complete.");
            var message = ex is TimeoutException or OperationCanceledException
                ? "Payment verification took too long. Your payment result is not confirmed. Check payment status later."
                : ex is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized }
                    ? "Sign in again to check payment status. Your payment result is not confirmed."
                    : "Payment status could not be verified. Check your connection and try again later. No payment result has been confirmed.";
            SetPending(account, request, message, cancellationToken);
        }
        finally
        {
            _checkoutLock.Release();
        }
    }

    private void SetPending(AccountContext account, BillingCheckoutReturnRequest request, string message,
        CancellationToken token, DateTimeOffset? retryAt = null)
    {
        if (!IsCurrent(account, token)) return;
        var dismissed = _pendingCheckouts.TryGetValue(account, out var previous) && previous.BannerDismissed;
        // Retain every owned checkout. A deliberate retry moves an unconfirmed item to
        // the back so another pending checkout can be verified on the next explicit check.
        foreach (var queued in _pendingCheckouts.Values)
            if (!IsCurrent(queued.Account, default)) _pendingCheckouts.TryRemove(queued.Account, out _);
        _pendingCheckouts[account] = new PendingCheckout(account, request, message,
            retryAt ?? _clock.GetUtcNow().AddSeconds(30), Interlocked.Increment(ref _pendingSequence), dismissed);
        PersistPending(_pendingCheckouts[account]);
        // The shell owns pending feedback. Do not load billing again for an unpaid checkout.
        if (_returnAttempts.CanPresent(account.Attempt))
            NavigateAfterReturn(request.ReturnTarget, refreshAccount: false);
        NotifyConfirmationProgressChanged();
    }

    private void PersistPending(PendingCheckout pending) => UpdateRecovery(() =>
        _returnAttempts.SavePendingCheckout(pending.Account.Attempt!, pending.Request,
            pending.RetryAt, pending.BannerDismissed));

    private void RestorePendingCheckouts() => UpdateRecovery(() =>
    {
        foreach (var saved in _returnAttempts.RestorePendingCheckouts())
        {
            var account = _sessionFence.Capture() with { Attempt = saved.Attempt };
            if (!IsCurrent(account, default)) continue;
            _pendingCheckouts[account] = new PendingCheckout(account, saved.Request, UnconfirmedMessage,
                saved.RetryAt, Interlocked.Increment(ref _pendingSequence), saved.Dismissed);
            _handledCheckouts.TryAdd((account, saved.Request.AttemptId), 0);
        }
    });

    private void UpdateRecovery(Action update)
    {
        try { update(); }
        catch (OperationCanceledException) { /* Account changes must never adopt earlier recovery. */ }
        catch (Exception) { logger.Warn("Checkout recovery storage is unavailable."); }
    }

    private void NavigateAfterReturn(BillingCheckoutReturnTarget returnTarget, bool refreshAccount = true)
    {
        // Keep the external "settings" return value compatible with older checkouts.
        if (returnTarget == BillingCheckoutReturnTarget.AiAssistant)
            navigationService.NavigateTo(NavigationPageKeys.AiAssistantPage);
        else
            navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage, new AccountPlanNavigationRequest(AccountPlanSection.Plan, RefreshAccount: refreshAccount));
    }

    private static string ResolveCheckoutSuccessMessage(
        BillingCheckoutReturnTarget returnTarget,
        BillingCheckoutFinalizeResponseDto? response)
    {
        if (response?.Fulfilled != true)
        {
            return response?.Message
                ?? "Checkout returned. Billing is still finalizing; use Refresh billing in a moment if Kanban Tasker does not update automatically.";
        }

        if (response.CreditGrant is { CreditsGranted: > 0 } creditGrant &&
            IsPurchasedCreditGrant(creditGrant))
        {
            var creditMessage = $"{creditGrant.CreditsGranted.ToString("N0", CultureInfo.CurrentCulture)} AI credits added.";
            return returnTarget == BillingCheckoutReturnTarget.AiAssistant
                ? $"{creditMessage} You can continue using the AI assistant."
                : $"{creditMessage} Billing has been refreshed in Kanban Tasker; you can close the browser tab.";
        }

        return returnTarget == BillingCheckoutReturnTarget.AiAssistant
            ? "Credits added. You can continue using the AI assistant."
            : "Checkout completed. Billing has been refreshed in Kanban Tasker; you can close the browser tab.";
    }

    private static bool IsPurchasedCreditGrant(BillingCreditGrantSummaryDto creditGrant) =>
        string.Equals(creditGrant.GrantType, "purchased_topup", StringComparison.OrdinalIgnoreCase);
}
