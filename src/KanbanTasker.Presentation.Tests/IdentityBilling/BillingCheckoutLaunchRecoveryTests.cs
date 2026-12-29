using System.Reflection;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Auth;
using KanbanTasker.WinUI.Services.Billing;
using Xunit;

namespace KanbanTasker.Presentation.Tests.IdentityBilling;

public sealed class BillingCheckoutLaunchRecoveryTests
{
    [Theory]
    [InlineData("kanban-community", "Account")]
    [InlineData("hosted-test", "Account & plan")]
    public async Task SignInCallbackUsesTheCorrectAccountScreenAndConsumesTheMessageOnce(string scheme, string label)
    {
        var coordinator = new ExternalAuthReturnCoordinator(
            DispatchProxy.Create<INavigationService, AiAssistantCheckoutFeedbackTests.Proxy>(), new JsonSettings(),
            DispatchProxy.Create<ILoggerService, AiAssistantCheckoutFeedbackTests.Proxy>(),
            new WinUI.Configuration.ClientEnvironmentOptions { ProtocolScheme = scheme });
        using var attempt = coordinator.BeginAttempt($"{scheme}://auth/google", ExternalAuthOperation.SignIn);
        coordinator.QueueActivationUri(new Uri(attempt.ReturnUrl + "&googleAuthError=account_link_required"));
        await coordinator.ProcessPendingAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => attempt.Completion);
        Assert.EndsWith($"link Google in {label}.", error.Message);
        Assert.Equal(error.Message, coordinator.ConsumeStatusMessage());
        Assert.Null(coordinator.ConsumeStatusMessage());
    }

    [Fact]
    public void MultipleLaunchesSurviveGenerationResetWithoutCreatingPendingPaymentState()
    {
        var settings = new JsonSettings();
        var first = Store(settings, generation: 5);
        var a = first.Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        var b = first.Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.AiAssistant);
        var restarted = Store(settings);
        var restored = restarted.Resolve(a.Id, BillingReturnFlow.Checkout);
        Assert.NotNull(restored);
        Assert.Equal(0, restored.Generation);
        Assert.Equal(a.SessionScope, restored.SessionScope);
        Assert.Equal(b.Target, restarted.Resolve(b.Id, BillingReturnFlow.Checkout)!.Target);
        Assert.Empty(restarted.RestorePendingCheckouts());
        Assert.Null(restarted.Resolve(a.Id, BillingReturnFlow.Portal));
        Assert.Null(restarted.Resolve(Guid.NewGuid().ToString("N"), BillingReturnFlow.Checkout));
        restarted.RemoveCheckoutLaunch(restored);
        Assert.Null(Store(settings).Resolve(a.Id, BillingReturnFlow.Checkout));
        Assert.NotNull(Store(settings).Resolve(b.Id, BillingReturnFlow.Checkout));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(7, true)]
    public void OtherAccountOrNewSignInCannotAdoptCheckout(int account, bool rotateScope)
    {
        var settings = new JsonSettings();
        var attempt = Store(settings).Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        if (rotateScope) settings.Set(ExternalAuthReturnCoordinator.FeedbackScopeSetting, Guid.NewGuid().ToString("N"));
        Assert.Null(Store(settings, account).Resolve(attempt.Id, BillingReturnFlow.Checkout));
    }

    [Theory]
    [InlineData(-25)]
    [InlineData(1)]
    public void ExpiredOrFutureLaunchCannotBeRestored(int hours)
    {
        var settings = new JsonSettings();
        var attempt = Store(settings).Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        settings.Set(BillingReturnAttemptStore.CheckoutLaunchSettingKey,
            new[] { attempt with { CreatedAt = DateTimeOffset.UtcNow.AddHours(hours) } });
        Assert.Null(Store(settings).Resolve(attempt.Id, BillingReturnFlow.Checkout));
    }

    [Theory]
    [InlineData(BillingReturnAttemptStore.CheckoutLaunchSettingKey, false)]
    [InlineData(BillingReturnAttemptStore.CheckoutLaunchSettingKey, true)]
    [InlineData(ExternalAuthReturnCoordinator.FeedbackScopeSetting, false)]
    [InlineData(ExternalAuthReturnCoordinator.FeedbackScopeSetting, true)]
    public void FailedPersistencePreservesWarmOwnershipButNotInventedColdOwnership(string key, bool write)
    {
        var settings = new JsonSettings { FailedRead = write ? null : key, FailedWrite = write ? key : null };
        var store = Store(settings);
        var attempt = store.Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        Assert.Null(attempt.SessionScope);
        Assert.Same(attempt, store.Resolve(attempt.Id, BillingReturnFlow.Checkout));
        Assert.Null(Store(settings).Resolve(attempt.Id, BillingReturnFlow.Checkout));
    }

    [Theory]
    [InlineData(BillingReturnAttemptStore.CheckoutLaunchSettingKey)]
    [InlineData(ExternalAuthReturnCoordinator.FeedbackScopeSetting)]
    public void RestorationReadFailureIsNonFatalAndFailClosed(string key)
    {
        var settings = new JsonSettings();
        var attempt = Store(settings).Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        settings.FailedRead = key;
        Assert.Null(Store(settings).Resolve(attempt.Id, BillingReturnFlow.Checkout));
    }

    [Fact]
    public void MissingScopeInvalidFlowAndTargetCannotRestore()
    {
        var settings = new JsonSettings();
        var attempt = Store(settings).Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        foreach (var invalid in new[] { attempt with { SessionScope = null },
            attempt with { Flow = BillingReturnFlow.Portal }, attempt with { Target = (BillingCheckoutReturnTarget)99 } })
        {
            settings.Set(BillingReturnAttemptStore.CheckoutLaunchSettingKey, new[] { invalid });
            Assert.Null(Store(settings).Resolve(attempt.Id, BillingReturnFlow.Checkout));
        }
    }

    private static BillingReturnAttemptStore Store(JsonSettings settings, int account = 7, long generation = 0)
    {
        var session = DispatchProxy.Create<IBackendSessionService, BillingPortalRecoveryTests.SessionProxy>();
        var proxy = (BillingPortalRecoveryTests.SessionProxy)(object)session;
        proxy.Account = account;
        proxy.Generation = generation;
        return new(session, settings: settings);
    }

    private sealed class JsonSettings : ISettingsService
    {
        private readonly Dictionary<string, string> values = [];
        public string? FailedRead { get; set; }
        public string? FailedWrite { get; init; }
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue)
        {
            if (FailedRead == key) throw new InvalidOperationException("Synthetic read failure");
            return values.TryGetValue(key, out var value)
                ? Newtonsoft.Json.JsonConvert.DeserializeObject<T>(value)! : defaultValue;
        }
        public void Set<T>(string key, T value)
        {
            if (FailedWrite == key) throw new InvalidOperationException("Synthetic write failure");
            values[key] = Newtonsoft.Json.JsonConvert.SerializeObject(value);
            SettingChanged?.Invoke(this, key);
        }
    }
}
