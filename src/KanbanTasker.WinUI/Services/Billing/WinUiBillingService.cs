using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Services.Billing;

public sealed class WinUiBillingService(
    KanbanApiClient apiClient,
    IApiAccessTokenProvider apiAccessTokenProvider,
    IConfiguration configuration,
    IBillingBrowserLauncher browserLauncher,
    IBackendAvailabilityService backendAvailabilityService,
    IWorkspaceDataModeService dataModeService,
    Configuration.ClientEnvironmentOptions clientEnvironment,
    IBackendSessionService backendSessionService,
    BillingReturnAttemptStore? returnAttempts = null,
    BillingReadCooldownStore? readCooldown = null) : IClientBillingService
{
    private readonly BillingReadCooldownStore _readCooldown = readCooldown ?? new(configuration);
    private readonly BillingReturnAttemptStore _returnAttempts = returnAttempts ?? new(backendSessionService);
    private readonly object _checkoutLock = new();
    private readonly HashSet<ClientBillingAccountContext> _openingCheckouts = [];
    private const string AiCreditsTopUpFeature = "usage.ai_credits.topup";
    private const string AiAssistantFeature = "ai_assistant";
    private const string MaxWorkspacesFeature = "max_workspaces";
    private const string MaxBoardsFeature = "max_boards";
    private const string MaxTasksFeature = "max_tasks";
    private const int FreeCloudMaxWorkspaces = 1;
    private const int FreeCloudMaxBoards = 3;
    private const int FreeCloudMaxTasks = 75;
    private const string GooglePlaySubscriptionsUrl = "https://play.google.com/store/account/subscriptions";
    private static readonly TimeSpan RefreshCacheDuration = TimeSpan.FromSeconds(2);
    private readonly object _refreshLock = new();
    private Task<ClientBillingSnapshot>? _refreshTask;
    private ClientBillingSnapshot? _cachedSnapshot;
    private DateTimeOffset _cachedAt;
    private DateTimeOffset _retryAt;
    private int? _cooldownAccountId;
    private int? _refreshAccountId;
    private int? _cachedAccountId;
    private long _refreshGeneration;
    private long _refreshAuthenticationGeneration;
    private long _cachedAuthenticationGeneration;
    private CancellationToken _refreshCancellationToken;

    public bool IsCloudMode => dataModeService.IsCloudMode;

    public Task<ClientBillingSnapshot> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(false, cancellationToken);

    public Task<ClientBillingSnapshot> RefreshAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        if (!IsCloudMode)
        {
            return Task.FromResult(ClientBillingSnapshot.LocalOpen());
        }

        return RefreshCloudAsync(forceRefresh, cancellationToken);
    }

    public Task<ClientBillingSnapshot> RefreshCloudAsync(bool forceRefresh = true, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        account ??= CaptureBillingAccount();
        var authenticationGeneration = account.AuthenticationGeneration;
        var accountId = account.AccountId;
        EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
        lock (_refreshLock)
        {
            EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
            RestoreBillingCooldown(accountId);
            if (_cooldownAccountId == accountId && DateTimeOffset.UtcNow < _retryAt)
                return Task.FromResult(CreateBillingCooldownSnapshot());
            if (!forceRefresh
                && _cachedSnapshot is not null
                && _cachedAccountId == accountId
                && _cachedAuthenticationGeneration == authenticationGeneration
                && DateTimeOffset.UtcNow - _cachedAt < RefreshCacheDuration)
            {
                return Task.FromResult(_cachedSnapshot);
            }

            if (_refreshTask is { IsCompleted: false } && _refreshAccountId == accountId
                && _refreshAuthenticationGeneration == authenticationGeneration
                && !_refreshCancellationToken.IsCancellationRequested)
            {
                return _refreshTask.WaitAsync(cancellationToken);
            }

            _refreshAccountId = accountId;
            _refreshAuthenticationGeneration = authenticationGeneration;
            _refreshCancellationToken = cancellationToken;
            _refreshTask = RefreshCoreAsync(forceRefresh, accountId, authenticationGeneration, ++_refreshGeneration, cancellationToken);
            return _refreshTask;
        }
    }

    private async Task<ClientBillingSnapshot> RefreshCoreAsync(bool forceRefresh, int? accountId, long authenticationGeneration, long generation, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await LoadSnapshotAsync(forceRefresh, accountId, authenticationGeneration, generation, cancellationToken);
            lock (_refreshLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _refreshGeneration)
                    throw new ClientBillingAccountChangedException("The cloud account changed during billing refresh.");
                CommitBillingState(accountId, authenticationGeneration, () =>
                {
                    _cachedSnapshot = _cooldownAccountId == accountId && _retryAt != default ? null : snapshot;
                    _cachedAccountId = accountId;
                    _cachedAuthenticationGeneration = authenticationGeneration;
                    _cachedAt = DateTimeOffset.UtcNow;
                });
            }

            _returnAttempts.RecordCapability(new(accountId, authenticationGeneration), snapshot.IndependentCheckoutConfigured);
            return snapshot;
        }
        finally
        {
            lock (_refreshLock)
            {
                if (generation == _refreshGeneration) _refreshTask = null;
            }
        }
    }

    private async Task<ClientBillingSnapshot> LoadSnapshotAsync(bool forceRefresh, int? accountId, long authenticationGeneration, long generation, CancellationToken cancellationToken)
    {
        var backend = await backendAvailabilityService.CheckAsync(cancellationToken);
        if (!backend.IsAvailable)
        {
            return CreateCloudUnavailableSnapshot();
        }

        string? accessToken;
        try
        {
            EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
            accessToken = await apiAccessTokenProvider.GetAccessTokenAsync(cancellationToken);
            EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
        }
        catch (CloudEnvironmentAccessDeniedException)
        {
            return CreateEnvironmentAccessDeniedSnapshot();
        }
        catch (CloudSessionRefreshUnavailableException ex)
        {
            return new ClientBillingSnapshot(
                ClientBillingState.Unavailable,
                "Cloud session unavailable",
                ex.Message,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                true,
                false,
                false,
                null,
                null,
                null);
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new ClientBillingSnapshot(
                ClientBillingState.Unavailable,
                "Sign in required",
                backendSessionService.UsesServerSignIn
                    ? "Sign in again to refresh workspace access."
                    : "Sign in again to refresh cloud billing and workspace access.",
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                true,
                false,
                false,
                null,
                null,
                null);
        }

        try
        {
            var overview = await apiClient.GetBillingOverviewForAccountAsync(forceRefresh, accessToken, () =>
            {
                lock (_refreshLock)
                {
                    if (generation != _refreshGeneration)
                        throw new ClientBillingAccountChangedException("The cloud account changed during billing refresh.");
                    EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
                }
            }, cancellationToken);
            if (overview is null)
            {
                return CreateCloudUnavailableSnapshot();
            }

            lock (_refreshLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _refreshGeneration)
                    throw new ClientBillingAccountChangedException("The cloud account changed during billing refresh.");
                CommitBillingState(accountId, authenticationGeneration, () =>
                {
                    _readCooldown.Clear(accountId);
                    _retryAt = default;
                    _cooldownAccountId = null;
                });
            }

            var hosted = !backendSessionService.UsesServerSignIn;
            var status = hosted ? NormalizeManagementState(overview.Status) : overview.Status;
            var entitlements = overview.Entitlements;

            var disabled = string.Equals(status?.SubscriptionStatus, "disabled", StringComparison.OrdinalIgnoreCase);
            if (overview.BillingEnabled is bool enabled && enabled == disabled)
                return CreateCloudUnavailableSnapshot();

            if (disabled)
            {
                if (entitlements is null || !ClientBillingSnapshot.AllowsRemoteWorkspace(overview))
                    return CreateCloudUnavailableSnapshot();

                return new ClientBillingSnapshot(
                    ClientBillingState.CloudOpen,
                    "Self-hosted workspace",
                    "Workspace access is managed by your server.",
                    status, entitlements, null, null, overview.StorageUsage,
                    [], [], true, true, entitlements.GetBoolean(AiAssistantFeature, false),
                    entitlements.GetNumber(MaxWorkspacesFeature), entitlements.GetNumber(MaxBoardsFeature),
                    entitlements.GetNumber(MaxTasksFeature));
            }

            var independentCheckout = !hosted && IndependentBillingCatalog.IsConfigured(configuration, overview, accountId);
            var hostedPlans = hosted ? (overview.Plans ?? []).Select(ToPlanOption).ToList() : [];
            IReadOnlyList<BillingPlanOption> subscriptionPlans = independentCheckout
                ? IndependentBillingCatalog.Plans(overview)
                : hostedPlans.Where(plan => plan.IsSubscription).ToList();
            var creditPacks = hostedPlans.Where(plan => plan.IsCreditPack).ToList();
            var isFreeCloud = overview.BillingEnabled is null && IsFreeCloudStatus(status, entitlements);
            var hasWorkspaceAccess = ClientBillingSnapshot.AllowsRemoteWorkspace(overview);
            var hasAiAssistant = entitlements?.GetBoolean(AiAssistantFeature, false) == true;
            var maxWorkspaces = entitlements?.GetNumber(MaxWorkspacesFeature) ?? (isFreeCloud ? FreeCloudMaxWorkspaces : null);
            var maxBoards = entitlements?.GetNumber(MaxBoardsFeature) ?? (isFreeCloud ? FreeCloudMaxBoards : null);
            var maxTasks = entitlements?.GetNumber(MaxTasksFeature) ?? (isFreeCloud ? FreeCloudMaxTasks : null);
            var usage = hasWorkspaceAccess ? overview.UsageSummary : null;

            var state = ResolveState(status, hasWorkspaceAccess);
            return new ClientBillingSnapshot(
                state,
                hosted ? ResolveTitle(state, status) : hasWorkspaceAccess ? "Workspace access active" : "Workspace access restricted",
                hosted ? ResolveMessage(state, status) : "Your server manages workspace access and limits.",
                status,
                entitlements,
                usage,
                hasWorkspaceAccess ? overview.AiCredits : null,
                overview.StorageUsage,
                subscriptionPlans,
                creditPacks,
                true,
                hasWorkspaceAccess,
                hasAiAssistant,
                maxWorkspaces,
                maxBoards,
                maxTasks)
            {
                IndependentCheckoutConfigured = independentCheckout,
                IndependentPlanName = hosted ? null : IndependentBillingCatalog.CurrentName(overview)
            };
        }
        catch (Exception ex)
        {
            if (ex is KanbanApiException { StatusCode: HttpStatusCode.TooManyRequests } throttled)
            {
                lock (_refreshLock)
                {
                    if (generation == _refreshGeneration && !cancellationToken.IsCancellationRequested)
                    {
                        CommitBillingState(accountId, authenticationGeneration, () => RecordBillingCooldown(accountId, throttled));
                    }
                }
                return CreateBillingCooldownSnapshot();
            }
            if (ex is KanbanApiException denied && (denied.StatusCode == HttpStatusCode.Unauthorized
                || CloudEnvironmentAccessDeniedException.Matches(denied)))
            {
                EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
                var currentToken = await apiAccessTokenProvider.GetAccessTokenAsync(cancellationToken);
                EnsureCheckoutOwner(accountId, authenticationGeneration, cancellationToken);
                if (currentToken != accessToken)
                    throw new CloudSessionRefreshUnavailableException(backendSessionService.UsesServerSignIn
                        ? "Your session changed while checking access. Please refresh again."
                        : "Your cloud session refreshed during billing verification. Refresh billing again.");
            }
            if (ex is KanbanApiException apiException && CloudEnvironmentAccessDeniedException.Matches(apiException))
            {
                return CreateEnvironmentAccessDeniedSnapshot();
            }

            if (ex is KanbanApiException { Code: "billing_catalog_incomplete" })
            {
                return new ClientBillingSnapshot(
                    ClientBillingState.Unavailable,
                    "Access refresh delayed",
                    "Your subscription is active, but access could not be refreshed. Try again shortly.",
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    true,
                    false,
                    false,
                    null,
                    null,
                    null);
            }

            var isUnauthorized = ex is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized };
            if (!isUnauthorized && IsCloudUnavailable(ex))
            {
                return CreateCloudUnavailableSnapshot();
            }

            var deletionPending = ex is KanbanApiException { Code: "account_deletion_in_progress" };
            var independent = backendSessionService.UsesServerSignIn;
            var title = deletionPending ? "Account deletion" : isUnauthorized ? "Sign in required"
                : independent ? "Access unavailable" : "Billing unavailable";
            var message = (deletionPending, isUnauthorized, independent) switch
            {
                (true, _, true) => "Your account deletion is processing. Open Account to check its status.",
                (true, _, false) => "Your account deletion is processing. Open Account & plan to check its status.",
                (_, true, true) => "Sign in from Account to check workspace access.",
                (_, true, false) => "Sign in from Account & plan to load billing and workspace access.",
                (_, _, true) => "Your server could not verify access. Check the connection and retry.",
                _ => $"Unable to load billing status: {ex.Message}"
            };
            return new ClientBillingSnapshot(
                ClientBillingState.Unavailable,
                title,
                message,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                true,
                false,
                false,
                null,
                null,
                null);
        }
    }

    private ClientBillingSnapshot CreateBillingCooldownSnapshot() =>
        CreateCloudUnavailableSnapshot() with
        {
            Title = backendSessionService.UsesServerSignIn ? "Access refresh paused" : "Billing refresh paused",
            Message = backendSessionService.UsesServerSignIn
                ? "Your server is temporarily limiting requests. Please wait before refreshing again."
                : "Billing is temporarily limiting requests. Please wait before refreshing again."
        };

    private static ClientBillingSnapshot CreateCloudUnavailableSnapshot() =>
        new(
            ClientBillingState.Unavailable,
            "Kanban cloud unavailable",
            "Kanban cloud is not reachable right now. Check your connection and try again.",
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            true,
            false,
            false,
            null,
            null,
            null);

    private static ClientBillingSnapshot CreateEnvironmentAccessDeniedSnapshot() =>
        new(
            ClientBillingState.EnvironmentAccessDenied,
            "Environment access restricted",
            CloudEnvironmentAccessDeniedException.SafeMessage,
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            true,
            false,
            false,
            null,
            null,
            null);

    private static bool IsCloudUnavailable(Exception ex)
    {
        return ex is KanbanApiUnavailableException
            or CloudSessionRefreshUnavailableException
            or TimeoutException
            || ex is KanbanApiException
            {
                StatusCode: HttpStatusCode.ServiceUnavailable or HttpStatusCode.RequestTimeout
            };
    }

    public async Task<BillingUsageQuoteResponseDto> QuoteAiChatAsync(
        IReadOnlyList<ClientAiChatMessage> messages,
        string? workspaceId = null,
        string? boardId = null,
        bool allowDestructiveActions = false,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
    {
        account ??= CaptureBillingAccount();
        var token = await GetBillingAccountTokenAsync(account, cancellationToken);
        var request = new AiChatRequest(
            messages.Select(message => new AiChatMessage(message.Role, message.Content)).ToList(),
            workspaceId,
            boardId,
            allowDestructiveActions);

        var quote = await apiClient.QuoteAiChatUsageAsync(request, cancellationToken, token);
        EnsureCheckoutOwner(account.AccountId, account.AuthenticationGeneration, cancellationToken);
        return quote;
    }

    public async Task<string> StartCheckoutAsync(
        BillingPlanOption plan,
        BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        account ??= CaptureBillingAccount();
        if (backendSessionService.UsesServerSignIn)
        {
            var latest = await RefreshCloudAsync(true, cancellationToken, account);
            RequireIndependentOffer(account, latest, plan);
        }
        lock (_checkoutLock)
            if (!_openingCheckouts.Add(account))
                throw new InvalidOperationException("Checkout is already opening. Wait for it to finish before trying again.");
        try { return await StartOwnedCheckoutAsync(plan, returnTarget, cancellationToken, account); }
        finally { lock (_checkoutLock) _openingCheckouts.Remove(account); }
    }

    private void RequireIndependentOffer(ClientBillingAccountContext account, ClientBillingSnapshot latest, BillingPlanOption? plan)
    {
        lock (_refreshLock)
        {
            if (_cachedAccountId == account.AccountId && _cachedAuthenticationGeneration == account.AuthenticationGeneration
                && ReferenceEquals(_cachedSnapshot, latest) && latest.IndependentCheckoutConfigured
                && (plan is null ? latest.Status?.ManagementMode == "portal"
                    : IndependentBillingCatalog.IsCurrentOffer(latest.SubscriptionPlans, plan)))
                return;
        }

        throw new InvalidOperationException("Your server could not confirm this offer. Refresh access and try again.");
    }

    private async Task<string> StartOwnedCheckoutAsync(BillingPlanOption plan, BillingCheckoutReturnTarget returnTarget,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        if (plan.IsCreditPack)
        {
            await apiClient.EnsureAiRegionAvailableAsync(cancellationToken);
            EnsureCheckoutOwner(account.AccountId, account.AuthenticationGeneration, cancellationToken);
        }

        var attempt = _returnAttempts.Begin(BillingReturnFlow.Checkout, returnTarget, account);
        var accessToken = await GetBillingAccountTokenAsync(new(attempt.AccountId, attempt.Generation), cancellationToken);
        var response = await apiClient.CreateBillingCheckoutAsync(
            new BillingCheckoutRequestDto(
                plan.PlanCode,
                BillingReturnAttemptStore.AddToUrl(GetCheckoutSuccessUrl(returnTarget), attempt),
                BillingReturnAttemptStore.AddToUrl(GetCheckoutCancelUrl(returnTarget), attempt)),
            cancellationToken, accessToken);
        if (!_returnAttempts.IsCurrent(attempt)) throw new ClientBillingAccountChangedException("The cloud account changed before checkout opened.");
        var launched = await LaunchForOwnerAsync(response.CheckoutUrl, attempt);
        if (launched && backendSessionService.UsesServerSignIn &&
            string.Equals(configuration["Billing:CheckoutReturnMode"], "Web", StringComparison.OrdinalIgnoreCase))
            return "Complete checkout in your browser, then return here and select Refresh billing.";
        return launched
            ? "Checkout opened in your browser. After payment, Windows should return you to Kanban Tasker automatically. You can close the browser tab once Kanban Tasker shows the updated billing status."
            : $"Checkout is ready: {response.CheckoutUrl}. Complete it in your browser, then return here and use Refresh billing if Kanban Tasker does not update automatically.";
    }

    private async Task<bool> LaunchForOwnerAsync(string url, BillingReturnAttempt attempt)
    {
        if (!_returnAttempts.IsCurrent(attempt)) throw new ClientBillingAccountChangedException("The cloud account changed before billing opened.");
        try
        {
            var launched = await browserLauncher.LaunchAsync(url, () => _returnAttempts.IsCurrent(attempt));
            if (!_returnAttempts.IsCurrent(attempt)) throw new ClientBillingAccountChangedException("The cloud account changed while billing opened.");
            return launched;
        }
        catch (Exception) when (!_returnAttempts.IsCurrent(attempt))
        {
            throw new ClientBillingAccountChangedException("The cloud account changed while billing opened.");
        }
    }

    public async Task<BillingCheckoutFinalizeResponseDto> FinalizeCheckoutAsync(
        string provider,
        string providerSessionId,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null)
    {
        account ??= CaptureBillingAccount();
        var generation = account.AuthenticationGeneration;
        var accountId = account.AccountId;
        var accessToken = await GetBillingAccountTokenAsync(account, cancellationToken);
        var response = await apiClient.FinalizeBillingCheckoutAsync(
            new BillingCheckoutFinalizeRequestDto(provider, providerSessionId),
            cancellationToken, accessToken);
        EnsureCheckoutOwner(accountId, generation, cancellationToken);
        // A pending payment cannot change the balance. Fulfillment is authoritative;
        // an already-positive balance is not evidence that this checkout completed.
        if (response.Fulfilled)
        {
            _ = await RefreshCloudAsync(true, cancellationToken, account);
            EnsureCheckoutOwner(accountId, generation, cancellationToken);
        }
        return response;
    }

    private void EnsureCheckoutOwner(int? accountId, long generation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommitBillingState(accountId, generation, () => { });
    }

    private void CommitBillingState(int? accountId, long generation, Action commit)
    {
        try
        {
            if (accountId is int id) backendSessionService.CommitAccountState(id, generation, commit);
            else
            {
                // Signed-out snapshots contain no protected billing state.
                if (backendSessionService.GetRememberedUser() is not null || generation != backendSessionService.AuthenticationGeneration)
                    throw new OperationCanceledException();
                commit();
            }
        }
        catch (OperationCanceledException)
        {
            throw new ClientBillingAccountChangedException("The cloud account changed during billing verification.");
        }
    }

    private ClientBillingAccountContext CaptureBillingAccount()
    {
        var generation = backendSessionService.AuthenticationGeneration;
        return new(backendSessionService.GetRememberedUser()?.Id, generation);
    }

    private async Task<string> GetBillingAccountTokenAsync(ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        EnsureCheckoutOwner(account.AccountId, account.AuthenticationGeneration, cancellationToken);
        var token = await apiAccessTokenProvider.GetAccessTokenAsync(cancellationToken);
        EnsureCheckoutOwner(account.AccountId, account.AuthenticationGeneration, cancellationToken);
        if (account.AccountId is null || string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Sign in again before using cloud billing.");
        return token;
    }

    public async Task<BillingLifecycleSyncResponseDto?> SyncLifecycleAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
    {
        if (!IsCloudMode)
        {
            return null;
        }

        account ??= CaptureBillingAccount();
        var authenticationGeneration = account.AuthenticationGeneration;
        var accountId = account.AccountId;
        try
        {
            if (IsBillingRefreshPaused(account, cancellationToken)) return null;
            var accessToken = await GetBillingAccountTokenAsync(account, cancellationToken);
            if (IsBillingRefreshPaused(account, cancellationToken)) return null;
            BillingLifecycleSyncResponseDto? response;
            try
            {
                response = await apiClient.SyncBillingLifecycleAsync(cancellationToken, accessToken);
            }
            catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                lock (_refreshLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CommitBillingState(accountId, authenticationGeneration, () =>
                    {
                        RecordBillingCooldown(accountId, ex);
                        // A previously started overview must not clear this newer throttle.
                        _refreshGeneration++;
                        _refreshTask = null;
                    });
                }
                return null;
            }
            if (response is null) return null;
            lock (_refreshLock)
            {
                CommitBillingState(accountId, authenticationGeneration, () =>
                {
                    _cachedSnapshot = null;
                    _cachedAt = DateTimeOffset.MinValue;
                    _refreshGeneration++;
                    _refreshTask = null;
                });
            }

            return response;
        }
        catch
        {
            return null;
        }
    }

    private bool IsBillingRefreshPaused(ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        lock (_refreshLock)
        {
            EnsureCheckoutOwner(account.AccountId, account.AuthenticationGeneration, cancellationToken);
            RestoreBillingCooldown(account.AccountId);
            return _cooldownAccountId == account.AccountId && DateTimeOffset.UtcNow < _retryAt;
        }
    }

    private void RestoreBillingCooldown(int? accountId)
    {
        var persisted = _readCooldown.Read(accountId);
        if (persisted > DateTimeOffset.UtcNow && (_cooldownAccountId != accountId || persisted > _retryAt))
        {
            _retryAt = persisted;
            _cooldownAccountId = accountId;
        }
    }

    // Called under _refreshLock and an account-owned commit by both refresh transports.
    private void RecordBillingCooldown(int? accountId, KanbanApiException throttled)
    {
        var delay = throttled.RetryAfter is { } supplied && supplied > TimeSpan.Zero
            ? supplied : TimeSpan.FromSeconds(60);
        delay = delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay;
        var now = DateTimeOffset.UtcNow;
        var retryAt = now + delay;
        if (_cooldownAccountId != accountId || retryAt > _retryAt) _retryAt = retryAt;
        _cooldownAccountId = accountId;
        _readCooldown.Save(accountId, _retryAt);
        _cachedSnapshot = null;
    }

    public async Task<string> OpenPortalAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (backendSessionService.UsesServerSignIn)
        {
            account ??= CaptureBillingAccount();
            var latest = await RefreshCloudAsync(true, cancellationToken, account);
            RequireIndependentOffer(account, latest, null);
        }
        var attempt = _returnAttempts.Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings, account);
        var accessToken = await GetBillingAccountTokenAsync(new(attempt.AccountId, attempt.Generation), cancellationToken);
        var response = await apiClient.CreateBillingPortalAsync(new BillingPortalRequestDto(BillingReturnAttemptStore.AddToUrl(GetPortalReturnUrl(), attempt)), cancellationToken, accessToken);
        if (!_returnAttempts.IsCurrent(attempt)) throw new ClientBillingAccountChangedException("The cloud account changed before billing management opened.");
        if (string.Equals(response.ManagementMode, "app_store", StringComparison.OrdinalIgnoreCase))
        {
            return response.Message ?? "This subscription is managed by the Apple App Store.";
        }

        if (string.Equals(response.ManagementMode, "play_store", StringComparison.OrdinalIgnoreCase))
        {
            var launchedGooglePlay = await LaunchForOwnerAsync(GooglePlaySubscriptionsUrl, attempt);
            return launchedGooglePlay
                ? "Google Play subscription management opened in your browser."
                : $"Manage this subscription in Google Play: {GooglePlaySubscriptionsUrl}";
        }

        if (string.IsNullOrWhiteSpace(response.PortalUrl))
        {
            return response.Message ?? "Billing portal is not available for this account.";
        }

        var launched = await LaunchForOwnerAsync(response.PortalUrl, attempt);
        return launched
            ? "Billing portal opened in your browser."
            : $"Billing portal is ready: {response.PortalUrl}";
    }

    public string GetCheckoutSuccessUrl(BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings)
    {
        var provider = Uri.EscapeDataString(configuration["Billing:CheckoutProvider"] ?? "stripe");
        var target = ToReturnTargetValue(returnTarget);
        if (IsDesktopBridgeReturnMode())
        {
            return BuildDesktopBridgeReturnUrl($"result=success&provider={provider}&session_id={{CHECKOUT_SESSION_ID}}&return_to={target}");
        }

        var protocolDefault = $"{clientEnvironment.ProtocolScheme}://billing/checkout/success?provider={provider}&session_id={{CHECKOUT_SESSION_ID}}&return_to={target}";
        return SetReturnTarget(BillingReturnUrls.Resolve(configuration, clientEnvironment.WebBaseUrl,
            "CheckoutSuccessUrl", protocolDefault,
            $"?checkout=success&provider={provider}&session_id={{CHECKOUT_SESSION_ID}}"), target);
    }

    public string GetCheckoutCancelUrl(BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings)
    {
        var target = ToReturnTargetValue(returnTarget);
        if (IsDesktopBridgeReturnMode())
        {
            return BuildDesktopBridgeReturnUrl($"result=cancel&return_to={target}");
        }

        return SetReturnTarget(BillingReturnUrls.Resolve(configuration, clientEnvironment.WebBaseUrl,
            "CheckoutCancelUrl", $"{clientEnvironment.ProtocolScheme}://billing/checkout/cancel?return_to={target}",
            "?checkout=cancel"), target);
    }

    public string GetPortalReturnUrl() =>
        IsDesktopBridgeReturnMode()
            ? BuildDesktopBridgeReturnUrl("billing_portal=return")
            : BillingReturnUrls.Resolve(configuration, clientEnvironment.WebBaseUrl,
                "PortalReturnUrl", $"{clientEnvironment.ProtocolScheme}://billing/portal/return",
                backendSessionService.UsesServerSignIn ? "?billing_portal=return" : "");

    private static ClientBillingState ResolveState(BillingStatusDto? status, bool hasWorkspaceAccess)
    {
        if (status?.SubscriptionStatus is "past_due" or "unpaid")
        {
            return ClientBillingState.PastDue;
        }

        return hasWorkspaceAccess ? ClientBillingState.Active : ClientBillingState.Required;
    }

    private static bool IsFreeCloudStatus(BillingStatusDto? status, BillingEntitlementsDto? entitlements) =>
        IsFreePlan(status?.PlanCode) || IsFreePlan(entitlements?.PlanCode);

    private static bool IsFreePlan(string? planCode) =>
        string.Equals(planCode, "free", StringComparison.OrdinalIgnoreCase);

    private static BillingStatusDto? NormalizeManagementState(BillingStatusDto? status)
    {
        if (status is null || status.ManagementMode == "disabled" || IsComplimentaryAccess(status))
        {
            return status;
        }

        if (IsManagedPaidStatus(status))
        {
            return status;
        }

        return status with
        {
            CurrentPeriodEnd = null,
            CancelAtPeriodEnd = false,
            Provider = null,
            ManagementMode = "checkout",
            ManagementMessage = "Upgrade to Personal for unlimited cloud workspaces, hosted AI, attachments, and Microsoft To Do import."
        };
    }

    private static bool IsManagedPaidStatus(BillingStatusDto status) =>
        !string.IsNullOrWhiteSpace(status.Provider) &&
        !string.Equals(status.PlanCode, "free", StringComparison.OrdinalIgnoreCase) &&
        status.SubscriptionStatus is "active" or "trialing" or "past_due" or "unpaid";

    private static bool IsComplimentaryAccess(BillingStatusDto status) =>
        string.Equals(status.AccessSource, "complimentary", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status.ManagementMode, "complimentary", StringComparison.OrdinalIgnoreCase);

    private bool IsDesktopBridgeReturnMode() =>
        string.Equals(configuration["Billing:CheckoutReturnMode"], "DesktopBridge", StringComparison.OrdinalIgnoreCase);

    private string BuildDesktopBridgeReturnUrl(string query)
    {
        var baseUrl = BackendAddressResolver.Resolve(
            configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false)).TrimEnd('/');
        return $"{baseUrl}/billing/checkout/return?{query}";
    }

    private static string ToReturnTargetValue(BillingCheckoutReturnTarget returnTarget) =>
        returnTarget == BillingCheckoutReturnTarget.AiAssistant ? "ai_assistant" : "settings";

    private static string SetReturnTarget(string url, string target)
    {
        // The launch intent and its correlated callback must agree, even when a
        // configured URL already specifies a different (or duplicate) destination.
        var fragmentIndex = url.IndexOf('#');
        var address = fragmentIndex < 0 ? url : url[..fragmentIndex];
        var fragment = fragmentIndex < 0 ? string.Empty : url[fragmentIndex..];
        var queryIndex = address.IndexOf('?');
        var path = queryIndex < 0 ? address : address[..queryIndex];
        var query = queryIndex < 0 ? [] : address[(queryIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries);
        var parameters = query.Where(part => !Uri.UnescapeDataString(part.Split('=')[0])
            .Equals("return_to", StringComparison.OrdinalIgnoreCase)).ToList();
        parameters.Add("return_to=" + Uri.EscapeDataString(target));
        return path + "?" + string.Join("&", parameters) + fragment;
    }

    private static string ResolveTitle(ClientBillingState state, BillingStatusDto? status) => state switch
    {
        ClientBillingState.Active when string.Equals(status?.PlanCode, "free", StringComparison.OrdinalIgnoreCase) => "Free Cloud",
        ClientBillingState.Active => string.IsNullOrWhiteSpace(status?.PlanCode) ? "Cloud workspace active" : status.PlanCode,
        ClientBillingState.PastDue => "Billing issue",
        ClientBillingState.Required => "Subscription required",
        ClientBillingState.EnvironmentAccessDenied => "Environment access restricted",
        _ => "Billing unavailable"
    };

    private static string ResolveMessage(ClientBillingState state, BillingStatusDto? status) => state switch
    {
        ClientBillingState.Active when IsCancellationScheduled(status) => "Cloud access remains active until the cancellation date.",
        ClientBillingState.Active => ResolveManagementMessage(status),
        ClientBillingState.PastDue => "Update billing to keep using the hosted workspace.",
        ClientBillingState.Required when status?.ManagementMode == "play_store" => ResolveManagementMessage(status),
        ClientBillingState.Required => "Subscribe to use cloud workspace sync and hosted AI.",
        ClientBillingState.EnvironmentAccessDenied => CloudEnvironmentAccessDeniedException.SafeMessage,
        _ => "Billing status is temporarily unavailable."
    };

    private static string ResolveManagementMessage(BillingStatusDto? status) => status?.ManagementMode switch
    {
        "app_store" => status.ManagementMessage ?? "This subscription is managed by the Apple App Store.",
        "play_store" => "This subscription is managed by Google Play. Manage or cancel it there before choosing another subscription.",
        "portal" => status.ManagementMessage ?? "This subscription is managed on web.",
        "complimentary" when string.Equals(status.AccessGrantType, "store_review", StringComparison.OrdinalIgnoreCase) =>
            ResolveComplimentaryAccessMessage(status, isStoreReview: true),
        "complimentary" => ResolveComplimentaryAccessMessage(status, isStoreReview: false),
        "disabled" => "Billing is disabled for this backend.",
        _ => status?.ManagementMessage ?? "Subscription is active."
    };

    private static string ResolveComplimentaryAccessMessage(BillingStatusDto status, bool isStoreReview)
    {
        var accessKind = isStoreReview ? "complimentary review access" : "complimentary access";
        var accessThrough = status.AccessExpiresAt is DateTimeOffset expiration
            ? $" through {expiration.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}"
            : string.Empty;
        return $"Personal plan — {accessKind}{accessThrough}. " +
            "No payment method or provider subscription is attached to this access.";
    }

    private static bool IsCancellationScheduled(BillingStatusDto? status) =>
        status?.CancelAtPeriodEnd == true && status.CurrentPeriodEnd is not null;

    private static BillingPlanOption ToPlanOption(BillingPlanDto plan)
    {
        var topUpCredits = GetNumericFeature(plan.EffectiveFeatures, AiCreditsTopUpFeature);
        var isCreditPack = topUpCredits > 0;
        var interval = plan.BillingInterval ?? string.Empty;
        var isSubscription = !isCreditPack
            && !interval.Equals("one_time", StringComparison.OrdinalIgnoreCase)
            && !interval.Equals("free", StringComparison.OrdinalIgnoreCase);
        var price = FormatPrice(plan);
        var summaryText = FormatPlanSummary(plan);
        var displayName = GetPlanDisplayName(plan);
        var buttonText = isCreditPack
            ? $"Buy {topUpCredits:N0} credits{(string.IsNullOrWhiteSpace(price) ? string.Empty : $" - {price}")}"
            : plan.PlanCode.Equals("personal_monthly", StringComparison.OrdinalIgnoreCase)
                ? "Subscribe to Personal"
                : $"Subscribe to {displayName}";

        return new BillingPlanOption(
            plan,
            plan.PlanCode,
            displayName,
            interval,
            price,
            summaryText,
            buttonText,
            isSubscription,
            isCreditPack,
            topUpCredits,
            plan.CheckoutAvailable ?? true,
            plan.CheckoutUnavailableReason);
    }

    private static string GetPlanDisplayName(BillingPlanDto plan)
    {
        if (plan.PlanCode.Equals("free", StringComparison.OrdinalIgnoreCase))
        {
            return "Free Cloud";
        }

        if (plan.PlanCode.Equals("personal_monthly", StringComparison.OrdinalIgnoreCase))
        {
            return "Personal Monthly";
        }

        return string.IsNullOrWhiteSpace(plan.DisplayName)
            ? plan.PlanCode
            : plan.DisplayName;
    }

    private static string FormatPlanSummary(BillingPlanDto plan)
    {
        const long personalStorageFallbackBytes = 26_843_545_600L;
        const long otherPlanStorageFallbackBytes = 5_368_709_120L;
        var features = plan.EffectiveFeatures;
        if (plan.PlanCode.Equals("free", StringComparison.OrdinalIgnoreCase))
        {
            var boards = TryGetNullableLongFeature(features, "max_boards") ?? FreeCloudMaxBoards;
            var tasks = TryGetNullableLongFeature(features, "max_tasks") ?? FreeCloudMaxTasks;
            var workspaces = TryGetNullableLongFeature(features, "max_workspaces") ?? FreeCloudMaxWorkspaces;
            var lists = TryGetNullableLongFeature(features, "max_lists") ?? 3;
            var listItems = TryGetNullableLongFeature(features, "max_list_items") ?? 30;
            return $"{workspaces:N0} {(workspaces == 1 ? "workspace" : "workspaces")}, {boards:N0} {(boards == 1 ? "board" : "boards")}, {tasks:N0} tasks total across your account (completed tasks count until archived), {lists:N0} lists, {listItems:N0} list items, due reminders, no attachments, no Kora AI, no Microsoft To Do import.";
        }

        var maxWorkspaces = TryGetNullableLongFeature(features, "max_workspaces");
        var maxBoards = TryGetNullableLongFeature(features, "max_boards");
        var maxTasks = TryGetNullableLongFeature(features, "max_tasks");
        var maxLists = TryGetNullableLongFeature(features, "max_lists");
        var maxListItems = TryGetNullableLongFeature(features, "max_list_items");
        var storageBytes = TryGetNullableLongFeature(features, "attachments.storage_bytes")
            ?? (plan.PlanCode.Equals("personal_monthly", StringComparison.OrdinalIgnoreCase)
                ? personalStorageFallbackBytes
                : otherPlanStorageFallbackBytes);
        var monthlyCredits = GetNumericFeature(features, "usage.ai_credits.monthly");
        var attachmentsEnabled = TryGetBooleanFeature(features, "attachments.enabled", defaultValue: true);
        var aiEnabled = TryGetBooleanFeature(features, "ai_assistant", defaultValue: true);
        var microsoftTodoEnabled = TryGetBooleanFeature(features, "integrations.microsoft_todo", defaultValue: true);

        var parts = new List<string>
        {
            maxWorkspaces is null ? "Unlimited workspaces" : $"{maxWorkspaces.Value:N0} workspaces",
            maxBoards is null ? "Unlimited boards" : $"{maxBoards.Value:N0} boards",
            maxTasks is null ? "Unlimited tasks" : $"{maxTasks.Value:N0} tasks",
            maxLists is null ? "Unlimited lists" : $"{maxLists.Value:N0} lists",
            maxListItems is null ? "Unlimited list items" : $"{maxListItems.Value:N0} list items",
            attachmentsEnabled ? $"{FormatBytes(storageBytes)} account attachment storage" : "No attachments",
            aiEnabled ? "Kora AI" : "No Kora AI",
            microsoftTodoEnabled ? "Microsoft To Do import (Beta)" : "No Microsoft To Do import",
            "Due reminders and notifications"
        };
        if (monthlyCredits > 0)
        {
            parts.Add($"{monthlyCredits:N0} AI credits per billing period");
            if (TryGetBooleanFeature(features, "usage.ai_credits.rollover", defaultValue: false))
            {
                parts.Add("unused AI credits roll over");
            }
            parts.Add("Optional AI credit packs");
        }

        return string.Join(", ", parts) + ".";
    }

    private static int GetNumericFeature(IReadOnlyDictionary<string, object?>? features, string key)
    {
        if (features is null || !features.TryGetValue(key, out var value))
        {
            return 0;
        }

        return value switch
        {
            int number => number,
            long number => checked((int)number),
            double number => checked((int)number),
            decimal number => checked((int)number),
            JsonElement { ValueKind: JsonValueKind.Number } json when json.TryGetInt32(out var parsed) => parsed,
            JsonElement { ValueKind: JsonValueKind.String } json when int.TryParse(json.GetString(), out var parsed) => parsed,
            string text when int.TryParse(text, out var parsed) => parsed,
            _ => 0
        };
    }

    private static long? TryGetNullableLongFeature(IReadOnlyDictionary<string, object?>? features, string key)
    {
        if (features is null || !features.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number => number,
            double number => checked((long)number),
            decimal number => checked((long)number),
            JsonElement { ValueKind: JsonValueKind.Number } json when json.TryGetInt64(out var parsed) => parsed,
            JsonElement { ValueKind: JsonValueKind.String } json when long.TryParse(json.GetString(), out var parsed) => parsed,
            string text when long.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    private static bool TryGetBooleanFeature(IReadOnlyDictionary<string, object?>? features, string key, bool defaultValue)
    {
        if (features is null || !features.TryGetValue(key, out var value) || value is null)
        {
            return defaultValue;
        }

        return value switch
        {
            bool boolean => boolean,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.String } json when bool.TryParse(json.GetString(), out var parsed) => parsed,
            string text when bool.TryParse(text, out var parsed) => parsed,
            _ => defaultValue
        };
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[index]}");
    }

    private static string FormatPrice(BillingPlanDto plan)
    {
        if (plan.UnitAmount is null)
        {
            return string.Empty;
        }

        var currency = string.IsNullOrWhiteSpace(plan.Currency)
            ? "USD"
            : plan.Currency.ToUpperInvariant();
        var amount = plan.UnitAmount.Value / 100m;
        return currency == "USD"
            ? string.Create(CultureInfo.InvariantCulture, $"${amount:0.00}")
            : string.Create(CultureInfo.InvariantCulture, $"{currency} {amount:0.00}");
    }
}
