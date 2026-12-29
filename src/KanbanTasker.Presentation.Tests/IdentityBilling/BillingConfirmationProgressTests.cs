using System.Reflection;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.Services.Billing;
using Xunit;
using KanbanTasker.Api.Client;
using System.Net;

namespace KanbanTasker.Presentation.Tests.IdentityBilling;

public sealed class BillingConfirmationProgressTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaidReturnRechecksPreviouslyUnpaidDismissedCheckoutAfterCooldown(bool restart)
    {
        var settings = new RecoverySettings();
        var original = new Fixture(settings);
        var callback = original.Callback();
        original.Coordinator.QueueActivationUri(callback);
        var first = original.Coordinator.ProcessPendingAsync();
        original.Requests[0].SetResult(Completed with { Fulfilled = false });
        await first;
        original.Coordinator.DismissPendingCheckoutBanner();
        original.Clock.Now += TimeSpan.FromSeconds(30);
        var returning = restart ? new Fixture(settings, original.Clock, generation: 0) : original;
        var before = returning.Requests.Count;

        returning.Coordinator.QueueActivationUri(callback);
        var paid = returning.Coordinator.ProcessPendingAsync();
        Assert.Equal(before + 1, returning.Requests.Count);
        Assert.True(returning.Coordinator.IsConfirmingCheckout);
        // Neither duplicate activations nor the manual action can overlap this check.
        returning.Coordinator.QueueActivationUri(callback);
        await returning.Coordinator.ProcessPendingAsync();
        await returning.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal(before + 1, returning.Requests.Count);
        returning.Requests[^1].SetResult(Completed);
        await paid;

        Assert.Equal(NavigationPageKeys.AccountPlanPage, returning.Navigations[^1]);
        Assert.Null(returning.Coordinator.PendingCheckoutMessage);
        Assert.Contains("Checkout completed", returning.Coordinator.ConsumeStatusMessage());
        returning.Coordinator.QueueActivationUri(callback);
        await returning.Coordinator.ProcessPendingAsync();
        Assert.Equal(before + 1, returning.Requests.Count);
        Assert.Null(new Fixture(settings, original.Clock).Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public async Task PendingReturnDuringCooldownNavigatesWithoutRequestOrResurrectingDismissal()
    {
        var settings = new RecoverySettings();
        var original = new Fixture(settings);
        var callback = original.Callback();
        original.Coordinator.QueueActivationUri(callback);
        var first = original.Coordinator.ProcessPendingAsync();
        original.Requests[0].SetResult(Completed with { Fulfilled = false });
        await first;
        original.Coordinator.DismissPendingCheckoutBanner();
        var restarted = new Fixture(settings, original.Clock, generation: 0);
        restarted.Coordinator.QueueActivationUri(callback);
        await restarted.Coordinator.ProcessPendingAsync();
        Assert.Empty(restarted.Requests);
        Assert.Equal(NavigationPageKeys.AccountPlanPage, Assert.Single(restarted.Navigations));
        Assert.True(restarted.Coordinator.IsPendingCheckoutBannerDismissed);
        Assert.Equal(TimeSpan.FromSeconds(30), restarted.Coordinator.PaymentStatusRetryAfter);
    }

    [Fact]
    public async Task PendingReturnChecksMatchingCheckoutRatherThanOlderPendingItem()
    {
        var f = await PendingFixture(new RecoverySettings());
        var callback = f.Callback("checkout/success?session_id=second");
        f.Coordinator.QueueActivationUri(callback);
        await f.Coordinator.ProcessPendingAsync();
        f.Clock.Now += TimeSpan.FromSeconds(30);
        f.Coordinator.QueueActivationUri(callback);
        var paid = f.Coordinator.ProcessPendingAsync();
        Assert.Equal(new[] { "test", "second" }, f.RequestSessions);
        f.Requests[1].SetResult(Completed);
        await paid;
        Assert.NotNull(f.Coordinator.PendingCheckoutMessage);
        Assert.DoesNotContain("2 checkouts", f.Coordinator.PendingCheckoutMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedUnconfirmedReturnStartsNewCooldownWithoutAutomaticRetry(bool throttled)
    {
        var f = new Fixture();
        var callback = f.Callback();
        f.Coordinator.QueueActivationUri(callback);
        var first = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await first;
        f.Clock.Now += TimeSpan.FromSeconds(30);
        f.Coordinator.QueueActivationUri(callback);
        var retry = f.Coordinator.ProcessPendingAsync();
        Assert.Equal(2, f.Requests.Count);
        if (throttled) f.Requests[1].SetException(new KanbanApiException(HttpStatusCode.TooManyRequests,
            "Synthetic throttle", retryAfter: TimeSpan.FromSeconds(120)));
        else f.Requests[1].SetResult(Completed with { Fulfilled = false });
        await retry;
        f.Coordinator.QueueActivationUri(callback);
        await f.Coordinator.ProcessPendingAsync();
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(throttled ? 120 : 30), f.Coordinator.PaymentStatusRetryAfter);
        Assert.False(f.Coordinator.IsConfirmingCheckout);
    }

    [Theory]
    [InlineData("session_id=test", "session_id=altered")]
    [InlineData("checkout/success?", "checkout/success?provider=paypal&")]
    public async Task PendingReturnCannotChangeSavedProviderOrSession(string oldValue, string newValue)
    {
        var f = new Fixture();
        var callback = f.Callback();
        f.Coordinator.QueueActivationUri(callback);
        var first = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await first;
        f.Clock.Now += TimeSpan.FromSeconds(30);
        f.Coordinator.QueueActivationUri(new Uri(callback.AbsoluteUri.Replace(oldValue, newValue)));
        await f.Coordinator.ProcessPendingAsync();
        Assert.Single(f.Requests);
        Assert.Single(f.Navigations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartPreservesPendingCooldownWithoutAutomaticRequests(bool throttled)
    {
        var settings = new RecoverySettings();
        var original = new Fixture(settings);
        var callback = original.Callback();
        original.Coordinator.QueueActivationUri(callback);
        var processing = original.Coordinator.ProcessPendingAsync();
        if (throttled) original.Requests[0].SetException(new KanbanApiException(HttpStatusCode.TooManyRequests,
            "Synthetic throttle", retryAfter: TimeSpan.FromSeconds(120)));
        else original.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        original.Clock.Now += TimeSpan.FromSeconds(5);
        var restarted = new Fixture(settings, original.Clock, generation: 0);
        Assert.NotNull(restarted.Coordinator.PendingCheckoutMessage);
        Assert.Equal(TimeSpan.FromSeconds(throttled ? 115 : 25), restarted.Coordinator.PaymentStatusRetryAfter);
        Assert.Empty(restarted.Requests);
        Assert.Empty(restarted.Navigations);
        restarted.Coordinator.QueueActivationUri(callback);
        await restarted.Coordinator.ProcessPendingAsync();
        await restarted.Coordinator.CheckPaymentStatusAsync();
        Assert.Empty(restarted.Requests);
        restarted.Clock.Now += TimeSpan.FromSeconds(throttled ? 115 : 25);
        var retry = restarted.Coordinator.CheckPaymentStatusAsync();
        Assert.Single(restarted.Requests);
        restarted.Requests[0].SetResult(Completed);
        await retry;
        Assert.Null(new Fixture(settings, original.Clock).Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public async Task InterruptedConfirmationIsRecoverableBeforeAnyResponse()
    {
        var settings = new RecoverySettings();
        var original = new Fixture(settings);
        original.Coordinator.QueueActivationUri(original.Callback());
        var processing = original.Coordinator.ProcessPendingAsync();
        var restarted = new Fixture(settings, original.Clock);
        Assert.NotNull(restarted.Coordinator.PendingCheckoutMessage);
        Assert.False(restarted.Coordinator.CanCheckPaymentStatus);
        Assert.Empty(restarted.Requests);
        original.Requests[0].SetResult(Completed);
        await processing;
    }

    [Fact]
    public async Task DismissalSurvivesRestartWithoutRemovingRecovery()
    {
        var settings = new RecoverySettings();
        var original = await PendingFixture(settings);
        original.Coordinator.DismissPendingCheckoutBanner();
        var restarted = new Fixture(settings, original.Clock);
        Assert.True(restarted.Coordinator.IsPendingCheckoutBannerDismissed);
        Assert.NotNull(restarted.Coordinator.PendingCheckoutMessage);
        Assert.False(restarted.Coordinator.CanCheckPaymentStatus);
        Assert.Empty(restarted.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DifferentAccountOrSignInCannotRestorePendingCheckout(bool differentAccount)
    {
        var settings = new RecoverySettings();
        var original = await PendingFixture(settings);
        if (!differentAccount) settings.Set(KanbanTasker.WinUI.Services.Auth.ExternalAuthReturnCoordinator.FeedbackScopeSetting,
            Guid.NewGuid().ToString("N"));
        var restarted = new Fixture(settings, original.Clock, accountId: differentAccount ? 8 : 7);
        Assert.Null(restarted.Coordinator.PendingCheckoutMessage);
        await restarted.Coordinator.CheckPaymentStatusAsync();
        Assert.Empty(restarted.Requests);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(25)]
    public async Task FutureOrExpiredCheckoutCannotRestore(int hours)
    {
        var settings = new RecoverySettings();
        var original = await PendingFixture(settings);
        original.Clock.Now += TimeSpan.FromHours(hours);
        Assert.Null(new Fixture(settings, original.Clock).Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public async Task CompletingOneCheckoutPreservesOtherPendingCheckoutInSameSignIn()
    {
        var settings = new RecoverySettings();
        var fixture = await PendingFixture(settings);
        fixture.Clock.Now += TimeSpan.FromSeconds(30);
        fixture.Coordinator.QueueActivationUri(fixture.Callback("checkout/success?session_id=second"));
        var processing = fixture.Coordinator.ProcessPendingAsync();
        fixture.Requests[1].SetResult(Completed);
        await processing;
        var saved = settings.Get<PendingBillingCheckout[]>(BillingReturnAttemptStore.CheckoutRecoverySettingKey, []);
        Assert.Equal("test", Assert.Single(saved).Request.ProviderSessionId);
        Assert.NotNull(new Fixture(settings, fixture.Clock).Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public async Task SavingNewSignInRecoveryPrunesInvalidatedSignInWithoutRestoringIt()
    {
        var settings = new RecoverySettings();
        await PendingFixture(settings);
        settings.Set(KanbanTasker.WinUI.Services.Auth.ExternalAuthReturnCoordinator.FeedbackScopeSetting,
            Guid.NewGuid().ToString("N"));
        var next = new Fixture(settings, accountId: 8);
        next.Coordinator.QueueActivationUri(next.Callback("checkout/success?session_id=new-sign-in"));
        var processing = next.Coordinator.ProcessPendingAsync();
        next.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        var saved = settings.Get<PendingBillingCheckout[]>(BillingReturnAttemptStore.CheckoutRecoverySettingKey, []);
        Assert.Equal(8, Assert.Single(saved).Attempt.AccountId);
        Assert.Null(new Fixture(settings, accountId: 7).Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public void CorruptRecoveryStorageCannotBreakStartup()
    {
        var settings = new RecoverySettings { FailReads = true };
        var restarted = new Fixture(settings);
        Assert.Null(restarted.Coordinator.PendingCheckoutMessage);
        Assert.Empty(restarted.Requests);
    }

    private static async Task<Fixture> PendingFixture(RecoverySettings settings)
    {
        var fixture = new Fixture(settings);
        fixture.Coordinator.QueueActivationUri(fixture.Callback());
        var processing = fixture.Coordinator.ProcessPendingAsync();
        fixture.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        return fixture;
    }

    private sealed class RecoverySettings : ISettingsService
    {
        private readonly Dictionary<string, string> _values = [];
        public bool FailReads { get; set; }
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue)
        {
            if (FailReads) throw new InvalidOperationException("Synthetic damaged storage");
            return _values.TryGetValue(key, out var value)
                ? Newtonsoft.Json.JsonConvert.DeserializeObject<T>(value)! : defaultValue;
        }
        public void Set<T>(string key, T value)
        {
            _values[key] = Newtonsoft.Json.JsonConvert.SerializeObject(value);
            SettingChanged?.Invoke(this, key);
        }
    }

    [Theory]
    [InlineData("settings", false)]
    [InlineData("ai_assistant", false)]
    [InlineData("settings", true)]
    public async Task DelayedReturnKeepsContentUntilVerificationAndAlwaysClearsProgress(string target, bool fails)
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback("checkout/success?session_id=test&return_to=" + target));
        var processing = f.Coordinator.ProcessPendingAsync();
        Assert.True(f.Coordinator.IsConfirmingCheckout);
        Assert.Empty(f.Navigations);
        Assert.Null(f.Coordinator.ConsumeStatusMessage());
        Assert.Equal(new[] { true }, f.Progress);
        if (fails) f.Requests[0].SetException(new HttpRequestException("Synthetic unavailable response"));
        else f.Requests[0].SetResult(Completed);
        await processing;
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.True(f.Progress.First());
        Assert.False(f.Progress.Last());
        Assert.Equal(target == "settings" ? NavigationPageKeys.AccountPlanPage : NavigationPageKeys.AiAssistantPage, Assert.Single(f.Navigations));
        Assert.Contains(fails ? "could not be verified" : target == "settings" ? "Checkout completed" : "Credits added", f.Coordinator.PendingCheckoutMessage ?? f.Coordinator.ConsumeStatusMessage());
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task ConcurrentAndRepeatedReturnsVerifyOnlyOnce()
    {
        var f = new Fixture();
        var uri = f.Callback();
        f.Coordinator.QueueActivationUri(uri);
        var first = f.Coordinator.ProcessPendingAsync();
        f.Coordinator.QueueActivationUri(uri);
        var second = f.Coordinator.ProcessPendingAsync();
        Assert.Single(f.Requests);
        await second;
        Assert.True(f.Coordinator.IsConfirmingCheckout);
        f.Requests[0].SetResult(Completed);
        await first;
        f.Coordinator.QueueActivationUri(uri);
        await f.Coordinator.ProcessPendingAsync();
        Assert.Single(f.Requests);
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Equal(new[] { true, false }, f.Progress);
    }

    [Fact]
    public async Task CancellationHidesProgressEvenBeforeUncooperativeRequestCompletes()
    {
        var f = new Fixture();
        using var cancellation = new CancellationTokenSource();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync(cancellation.Token);
        cancellation.Cancel();
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.False(f.Progress.Last());
        f.Requests[0].SetResult(Completed);
        await processing;
        Assert.Empty(f.Navigations);
        Assert.Null(f.Coordinator.ConsumeStatusMessage());
    }

    [Fact]
    public async Task PendingStopsAfterOneRequestAndOnlyExplicitRetryChecksAgain()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Contains("hasn't been confirmed", f.Coordinator.PendingCheckoutMessage);
        Assert.Null(f.Coordinator.ConsumeStatusMessage());
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Single(f.Requests);
        f.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.True(f.Coordinator.CanCheckPaymentStatus);
        var retry = f.Coordinator.CheckPaymentStatusAsync();
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal(2, f.Requests.Count);
        f.Requests[1].SetResult(Completed);
        await retry;
        Assert.Null(f.Coordinator.PendingCheckoutMessage);
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(0)]
    public async Task ThrottleHonorsRetryAfterWithoutPollingOrConnectionWarning(int seconds)
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetException(new KanbanApiException(HttpStatusCode.TooManyRequests, "Synthetic throttle", retryAfter: TimeSpan.FromSeconds(seconds)));
        await processing;
        Assert.Contains("rate-limited", f.Coordinator.PendingCheckoutMessage);
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        f.Clock.Now += TimeSpan.FromSeconds((seconds > 0 ? seconds : 60) - 1);
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Single(f.Requests);
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
        f.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(f.Coordinator.CanCheckPaymentStatus);
    }

    [Fact]
    public async Task AccountChangeClearsPendingActionWithoutSendingAnything()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        f.ChangeSession(BackendSessionChangeReason.SignedOut, false);
        f.Clock.Now += TimeSpan.FromMinutes(5);
        Assert.Null(f.Coordinator.PendingCheckoutMessage);
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(BackendSessionChangeReason.SignedOut, false)]
    [InlineData(BackendSessionChangeReason.SignedIn, false)]
    [InlineData(BackendSessionChangeReason.AccountDeleted, false)]
    [InlineData(BackendSessionChangeReason.Invalidated, false)]
    [InlineData(BackendSessionChangeReason.TokenRefreshed, true)]
    [InlineData(BackendSessionChangeReason.IdentityChanged, true)]
    public async Task ProgressRemainsBoundToOriginalAuthentication(BackendSessionChangeReason reason, bool retainsOwner)
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.ChangeSession(reason, retainsOwner);
        Assert.Equal(retainsOwner, f.Coordinator.IsConfirmingCheckout);
        Assert.Equal(retainsOwner, f.Progress.Last());
        f.Requests[0].SetResult(Completed);
        await processing;
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Equal(retainsOwner ? 1 : 0, f.Navigations.Count);
    }

    [Fact]
    public async Task CanceledReturnDoesNotShowProgressOrStartBilling()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback("checkout/cancel"));
        await f.Coordinator.ProcessPendingAsync();
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Empty(f.Progress);
        Assert.Empty(f.Requests);
    }

    [Theory]
    [InlineData("kanban-community://billing/checkout/success")]
    [InlineData("kanban-community://billing/checkout/success?session_id=test&billingAttempt=unknown")]
    [InlineData("another-client://billing/checkout/success?session_id=test")]
    public async Task UnownedReturnAndReadingProgressAreSideEffectFree(string uri)
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(new Uri(uri));
        await f.Coordinator.ProcessPendingAsync();
        for (var i = 0; i < 10; i++) Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Empty(f.Progress);
        Assert.Empty(f.Requests);
        Assert.Empty(f.Navigations);
    }

    private static BillingCheckoutFinalizeResponseDto Completed => new("stripe", "test", "completed", "subscription", true);

    [Fact]
    public async Task DismissRetainsRecoveryAndCooldownAndDoesNotResurrectOnDuplicateOrRetry()
    {
        var f = new Fixture();
        var callback = f.Callback();
        f.Coordinator.QueueActivationUri(callback);
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Coordinator.DismissPendingCheckoutBanner(); // Cannot hide active confirmation.
        Assert.False(f.Coordinator.IsPendingCheckoutBannerDismissed);
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        var message = f.Coordinator.PendingCheckoutMessage;
        var cooldown = f.Coordinator.PaymentStatusRetryAfter;
        f.Coordinator.DismissPendingCheckoutBanner();
        Assert.True(f.Coordinator.IsPendingCheckoutBannerDismissed);
        Assert.Equal(message, f.Coordinator.PendingCheckoutMessage);
        Assert.Equal(cooldown, f.Coordinator.PaymentStatusRetryAfter);
        Assert.Single(f.Requests);
        Assert.Single(f.Navigations);
        f.Coordinator.QueueActivationUri(callback);
        await f.Coordinator.ProcessPendingAsync();
        Assert.Single(f.Requests);
        Assert.True(f.Coordinator.IsPendingCheckoutBannerDismissed);
        f.Clock.Now += TimeSpan.FromSeconds(30);
        var retry = f.Coordinator.CheckPaymentStatusAsync();
        f.Requests[1].SetResult(Completed with { Fulfilled = false });
        await retry;
        Assert.True(f.Coordinator.IsPendingCheckoutBannerDismissed);
        Assert.NotNull(f.Coordinator.PendingCheckoutMessage);
        f.Clock.Now += TimeSpan.FromSeconds(30);
        retry = f.Coordinator.CheckPaymentStatusAsync();
        f.Requests[2].SetResult(Completed);
        await retry;
        Assert.Null(f.Coordinator.PendingCheckoutMessage);
        Assert.False(f.Coordinator.IsPendingCheckoutBannerDismissed);
    }

    [Fact]
    public async Task NewAttemptShowsItsOwnNoticeAfterEarlierDismissal()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        f.Coordinator.DismissPendingCheckoutBanner();
        f.Clock.Now += TimeSpan.FromSeconds(30);
        f.Coordinator.QueueActivationUri(f.Callback("checkout/success?session_id=other"));
        processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[1].SetResult(Completed with { Fulfilled = false });
        await processing;
        Assert.False(f.Coordinator.IsPendingCheckoutBannerDismissed);
    }

    [Fact]
    public async Task SecondReturnDuringCooldownRetainsBothAttemptsAndExplicitRetriesRotate()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        f.Coordinator.QueueActivationUri(f.Callback("checkout/success?session_id=other"));
        await f.Coordinator.ProcessPendingAsync();
        Assert.Single(f.Requests);
        Assert.Contains("2 checkouts", f.Coordinator.PendingCheckoutMessage);
        f.Clock.Now += TimeSpan.FromSeconds(30);
        var retry = f.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal("test", f.RequestSessions[1]);
        f.Requests[1].SetResult(Completed with { Fulfilled = false });
        await retry;
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
        f.Clock.Now += TimeSpan.FromSeconds(30);
        retry = f.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal("other", f.RequestSessions[2]);
        f.Requests[2].SetResult(Completed);
        await retry;
        Assert.NotNull(f.Coordinator.PendingCheckoutMessage);
        Assert.DoesNotContain("2 checkouts", f.Coordinator.PendingCheckoutMessage);
        retry = f.Coordinator.CheckPaymentStatusAsync();
        Assert.Equal("test", f.RequestSessions[3]);
        f.Requests[3].SetResult(Completed);
        await retry;
        Assert.Null(f.Coordinator.PendingCheckoutMessage);
    }

    [Fact]
    public async Task ExpiredPendingAttemptDisappearsFromReadOnlyProjectionWithoutRequest()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        var processing = f.Coordinator.ProcessPendingAsync();
        f.Requests[0].SetResult(Completed with { Fulfilled = false });
        await processing;
        f.Clock.Now += TimeSpan.FromDays(1);
        Assert.Null(f.Coordinator.PendingCheckoutMessage);
        Assert.False(f.Coordinator.CanCheckPaymentStatus);
        Assert.Equal(TimeSpan.Zero, f.Coordinator.PaymentStatusRetryAfter);
        await f.Coordinator.CheckPaymentStatusAsync();
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task UncooperativeDependencyTimesOutAndLateSuccessCannotPublish()
    {
        var f = new Fixture();
        f.Coordinator.QueueActivationUri(f.Callback());
        await f.Coordinator.ProcessPendingAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(f.Coordinator.IsConfirmingCheckout);
        Assert.Contains("took too long", f.Coordinator.PendingCheckoutMessage);
        Assert.Null(f.Coordinator.ConsumeStatusMessage());
        f.Requests[0].SetResult(Completed);
        Assert.Single(f.Navigations);
        Assert.Null(f.Coordinator.ConsumeStatusMessage());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnmeteredReturnPreservesOwnedRecoveryWithoutPaymentUiOrRequests(bool restart)
    {
        var settings = new RecoverySettings();
        var original = new Fixture(settings, independent: true);
        var callback = original.Callback();
        original.Coordinator.QueueActivationUri(callback);
        await original.Coordinator.ProcessPendingAsync();
        Assert.Empty(original.Requests);
        Assert.Empty(original.Navigations);
        Assert.Null(original.Coordinator.PendingCheckoutMessage);
        Assert.Null(original.Coordinator.ConsumeStatusMessage());
        Assert.False(original.Coordinator.CanCheckPaymentStatus);

        var resumed = restart ? new Fixture(settings, generation: 0, independent: true) : original;
        Assert.Null(resumed.Coordinator.PendingCheckoutMessage);
        resumed.CheckoutEnabled = true;
        resumed.Coordinator.QueueActivationUri(callback);
        var payment = resumed.Coordinator.ProcessPendingAsync();
        Assert.Single(resumed.Requests).SetResult(Completed);
        await payment;
        Assert.Null(resumed.Coordinator.PendingCheckoutMessage);
        Assert.Contains("Checkout completed", resumed.Coordinator.ConsumeStatusMessage());
    }

    private sealed class Fixture
    {
        public BillingCheckoutReturnCoordinator Coordinator { get; }
        public List<TaskCompletionSource<BillingCheckoutFinalizeResponseDto>> Requests { get; } = [];
        public List<string> RequestSessions { get; } = [];
        public List<NavigationPageKeys> Navigations { get; } = [];
        public List<bool> Progress { get; } = [];
        public TestClock Clock { get; }
        public bool CheckoutEnabled { get; set; }
        private readonly BillingReturnAttemptStore _attempts;
        private EventHandler<BackendSessionChangedEventArgs>? _sessionChanged;
        private long _generation;

        public Fixture(ISettingsService? settings = null, TestClock? clock = null, int accountId = 7, long generation = 4, bool independent = false)
        {
            Clock = clock ?? new();
            _generation = generation;
            var session = Proxy<IBackendSessionService>((method, args) =>
            {
                switch (method.Name)
                {
                    case "get_UsesServerSignIn": return independent;
                    case "add_SessionChanged": _sessionChanged += (EventHandler<BackendSessionChangedEventArgs>)args![0]!; return null;
                    case "remove_SessionChanged": _sessionChanged -= (EventHandler<BackendSessionChangedEventArgs>)args![0]!; return null;
                    case "get_AuthenticationGeneration": return _generation;
                    case nameof(IBackendSessionService.GetRememberedUser): return new AuthUserDto { Id = accountId };
                    case nameof(IBackendSessionService.CommitAccountState):
                        if ((int)args![0]! != accountId || (long)args[1]! != _generation) throw new OperationCanceledException();
                        ((Action)args[2]!)(); return null;
                    default: throw new InvalidOperationException("Unexpected session call: " + method.Name);
                }
            });
            _attempts = new(session, Clock, settings);
            var billing = Proxy<IClientBillingService>((method, args) =>
            {
                if (independent && method.Name == nameof(IClientBillingService.RefreshCloudAsync))
                    return Task.FromResult(ClientBillingSnapshot.LocalOpen() with
                    {
                        State = CheckoutEnabled ? ClientBillingState.Active : ClientBillingState.CloudOpen,
                        IndependentCheckoutConfigured = CheckoutEnabled
                    });
                Assert.Equal(nameof(IClientBillingService.FinalizeCheckoutAsync), method.Name);
                RequestSessions.Add((string)args![1]!);
                var request = new TaskCompletionSource<BillingCheckoutFinalizeResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                Requests.Add(request);
                return request.Task;
            });
            Coordinator = new(billing, Proxy<INavigationService>((method, args) =>
            {
                Assert.Equal(nameof(INavigationService.NavigateTo), method.Name);
                Navigations.Add((NavigationPageKeys)args![0]!);
                return null;
            }), Proxy<ILoggerService>((_, _) => null), new ClientEnvironmentOptions(), session, _attempts, Clock);
            Coordinator.ConfirmationProgressChanged += (_, _) => Progress.Add(Coordinator.IsConfirmingCheckout);
        }

        public void ChangeSession(BackendSessionChangeReason reason, bool retainsOwner)
        {
            if (!retainsOwner) _generation++;
            _sessionChanged?.Invoke(this, new BackendSessionChangedEventArgs(reason));
        }

        public Uri Callback(string suffix = "checkout/success?session_id=test")
        {
            var uri = new Uri(new ClientEnvironmentOptions().BuildProtocolUrl("billing/" + suffix));
            Assert.True(BillingCheckoutReturnParser.TryParse(uri, out var request, uri.Scheme));
            return new(BillingReturnAttemptStore.AddToUrl(uri.AbsoluteUri, _attempts.Begin(BillingReturnFlow.Checkout, request.ReturnTarget)));
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
