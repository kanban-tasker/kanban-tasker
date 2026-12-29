using System.Reflection;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Auth;
using KanbanTasker.WinUI.Services.Billing;
using Xunit;
using Newtonsoft.Json;

namespace KanbanTasker.Presentation.Tests.IdentityBilling;

public sealed class BillingPortalRecoveryTests
{
    [Fact]
    public void PortalRecordRoundTripsThroughProductionJsonSerializer()
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 4), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        var saved = settings.Get<BillingReturnAttempt?>(BillingReturnAttemptStore.PortalSettingKey, null);
        Assert.NotSame(original, saved);
        Assert.Equal(original, saved);
        Assert.False(string.IsNullOrEmpty(saved!.SessionScope));
        var restored = new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Resolve(original.Id, BillingReturnFlow.Portal);
        Assert.Equal(original with { Generation = 0 }, restored);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public void MalformedOrIncompleteStoredPortalIsIgnored(string json)
    {
        var settings = new MemorySettings();
        settings.Set(BillingReturnAttemptStore.PortalSettingKey, json);
        Assert.Null(new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Resolve("not-a-saved-attempt", BillingReturnFlow.Portal));
    }

    [Fact]
    public void SameSessionRestoresPortalAcrossProcessGenerationReset()
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 4), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        var restarted = new BillingReturnAttemptStore(Session(7, 0), settings: settings);
        var restored = restarted.Resolve(original.Id, BillingReturnFlow.Portal);
        Assert.NotNull(restored);
        Assert.Equal(0, restored.Generation);
        Assert.Equal(original.SessionScope, restored.SessionScope);
        Assert.True(restarted.IsCurrent(restored));
        Assert.Same(restored, restarted.Resolve(original.Id, BillingReturnFlow.Portal));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(7, true)]
    public void DifferentAccountOrNewSignInCannotAdoptPersistedPortal(int accountId, bool newSignIn)
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        if (newSignIn) settings.Set(ExternalAuthReturnCoordinator.FeedbackScopeSetting, Guid.NewGuid().ToString("N"));
        var restarted = new BillingReturnAttemptStore(Session(accountId, 0), settings: settings);
        Assert.Null(restarted.Resolve(original.Id, BillingReturnFlow.Portal));
    }

    [Theory]
    [InlineData(-25)]
    [InlineData(1)]
    public void ExpiredOrFuturePortalCannotRestore(int offsetHours)
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        settings.Set(BillingReturnAttemptStore.PortalSettingKey, original with { CreatedAt = DateTimeOffset.UtcNow.AddHours(offsetHours) });
        Assert.Null(new BillingReturnAttemptStore(Session(7, 0), settings: settings).Resolve(original.Id, BillingReturnFlow.Portal));
    }

    [Fact]
    public void UnrecognizedIdsAndCheckoutFlowCannotRestorePortal()
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        var restarted = new BillingReturnAttemptStore(Session(7, 0), settings: settings);
        Assert.Null(restarted.Resolve(Guid.NewGuid().ToString("N"), BillingReturnFlow.Portal));
        Assert.Null(restarted.Resolve(original.Id, BillingReturnFlow.Checkout));
        Assert.Null(restarted.Resolve(null, BillingReturnFlow.Portal));
    }

    [Fact]
    public void OnlyLatestPortalPersistsAndCheckoutDoesNotReplaceIt()
    {
        var settings = new MemorySettings();
        var store = new BillingReturnAttemptStore(Session(7, 0), settings: settings);
        var first = store.Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        var last = store.Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        var checkout = store.Begin(BillingReturnFlow.Checkout, BillingCheckoutReturnTarget.Settings);
        var restarted = new BillingReturnAttemptStore(Session(7, 0), settings: settings);
        Assert.Null(restarted.Resolve(first.Id, BillingReturnFlow.Portal));
        Assert.NotNull(restarted.Resolve(checkout.Id, BillingReturnFlow.Checkout));
        Assert.NotNull(restarted.Resolve(last.Id, BillingReturnFlow.Portal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedPortalPersistenceRetainsOnlyWarmSessionOwnership(bool readFails)
    {
        var settings = new MemorySettings { FailReads = readFails, FailWrites = !readFails };
        var session = Session(7, 4);
        var store = new BillingReturnAttemptStore(session, settings: settings);
        var attempt = store.Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        Assert.Null(attempt.SessionScope);
        Assert.Same(attempt, store.Resolve(attempt.Id, BillingReturnFlow.Portal));
        Assert.True(store.IsCurrent(attempt));
        Assert.Null(new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Resolve(attempt.Id, BillingReturnFlow.Portal));
        ((SessionProxy)(object)session).Generation++;
        Assert.Null(store.Resolve(attempt.Id, BillingReturnFlow.Portal));
    }

    [Fact]
    public void FailedPortalRecordWriteDoesNotAttachUnpersistedScopeToWarmAttempt()
    {
        var settings = new MemorySettings { FailedWriteKey = BillingReturnAttemptStore.PortalSettingKey };
        var store = new BillingReturnAttemptStore(Session(7, 4), settings: settings);
        var attempt = store.Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        Assert.Null(attempt.SessionScope);
        Assert.True(store.IsCurrent(attempt));
        Assert.Null(new BillingReturnAttemptStore(Session(7, 0), settings: settings)
            .Resolve(attempt.Id, BillingReturnFlow.Portal));
    }

    [Theory]
    [InlineData(BillingReturnAttemptStore.PortalSettingKey)]
    [InlineData(ExternalAuthReturnCoordinator.FeedbackScopeSetting)]
    public void FailedRestorationReadRejectsColdReturnWithoutThrowing(string failedKey)
    {
        var settings = new MemorySettings();
        var original = new BillingReturnAttemptStore(Session(7, 4), settings: settings)
            .Begin(BillingReturnFlow.Portal, BillingCheckoutReturnTarget.Settings);
        settings.FailedReadKey = failedKey;
        var restarted = new BillingReturnAttemptStore(Session(7, 0), settings: settings);
        Assert.Null(restarted.Resolve(original.Id, BillingReturnFlow.Portal));
        Assert.Null(restarted.LatestPortal);
    }

    private static IBackendSessionService Session(int account, long generation)
    {
        var proxy = DispatchProxy.Create<IBackendSessionService, SessionProxy>();
        var implementation = (SessionProxy)(object)proxy;
        implementation.Account = account;
        implementation.Generation = generation;
        return proxy;
    }

    public class SessionProxy : DispatchProxy
    {
        public int Account { get; set; }
        public long Generation { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IBackendSessionService.GetRememberedUser)) return new AuthUserDto { Id = Account };
            if (method.Name == "get_AuthenticationGeneration") return Generation;
            if (method.Name == nameof(IBackendSessionService.CommitAccountState))
            {
                if ((int)args![0]! != Account || (long)args[1]! != Generation) throw new OperationCanceledException();
                ((Action)args[2]!)();
            }
            return null;
        }
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = [];
        public bool FailReads { get; init; }
        public bool FailWrites { get; init; }
        public string? FailedReadKey { get; set; }
        public string? FailedWriteKey { get; init; }
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue)
        {
            if (FailReads || key == FailedReadKey) throw new InvalidOperationException("Synthetic settings read failure");
            if (!_values.TryGetValue(key, out var value)) return defaultValue;
            if (value is string serialized && typeof(T) != typeof(string))
            {
                try { return JsonConvert.DeserializeObject<T>(serialized) ?? defaultValue; }
                catch (JsonException) { return defaultValue; }
            }
            return value is T result ? result : defaultValue;
        }
        public void Set<T>(string key, T value)
        {
            if (FailWrites || key == FailedWriteKey) throw new InvalidOperationException("Synthetic settings write failure");
            _values[key] = value is string or bool or int or double ? value : JsonConvert.SerializeObject(value);
            SettingChanged?.Invoke(this, key);
        }
    }
}
