using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.WinUI.Services.Backend;
using KanbanTasker.WinUI.Services.DataMode;
using Microsoft.Extensions.Configuration;
using Xunit;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.Services;

namespace KanbanTasker.Presentation.Tests.IdentityBilling;

public sealed class ScopedSettingsServiceTests
{
    [Theory]
    [InlineData("Oidc")]
    [InlineData("Providers")]
    public void IndependentServersKeepSessionsSelectionsAndCheckoutReturnsSeparate(string mode)
    {
        var inner = new FakeSettingsService();
        ScopedSettingsService Server(string url)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Mode"] = mode,
                ["Authentication:Google:Enabled"] = (mode == "Providers").ToString(),
                ["Backend:BaseUrl"] = url
            }).Build();
            var suffix = IndependentSettingsScope.GetProviderScope(configuration);
            Assert.StartsWith(mode + ":", suffix);
            return new ScopedSettingsService(inner, CreateEnvironment("Community::" + suffix[..^2]));
        }

        foreach (var key in new[] { "CloudWorkspace.KanbanSession", "CloudWorkspace.Mode",
                     "CloudWorkspace.PendingBillingPortalReturn", "CloudWorkspace.Selection" })
        {
            inner.Set("Community::" + key, "unscoped");
            var a = Server("https://one.example.invalid");
            Assert.Empty(a.Get(key, ""));
            a.Set(key, "owner-a");
            var b = Server("https://two.example.invalid");
            Assert.Empty(b.Get(key, ""));
            b.Set(key, "owner-b");
            Assert.Equal("owner-a", Server("https://one.example.invalid").Get(key, ""));
            Assert.Equal("owner-b", b.Get(key, ""));
            Assert.Empty(Server("https://one.example.invalid:9443").Get(key, ""));
        }
    }

    [Fact]
    public async Task LocalOnlyModeDoesNotRequireAnOriginOrOverwritePreviousCloudState()
    {
        var settings = new FakeSettingsService();
        settings.Set("WorkspaceDataMode", "Cloud");
        settings.Set("CloudWorkspace.KanbanSession", "preserve");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CloudWorkspace:Enabled"] = "false",
            ["WorkspaceDataModeDefault"] = "Cloud",
            ["Authentication:Mode"] = "Providers"
        }).Build();

        Assert.Equal("LocalOnly::", IndependentSettingsScope.GetProviderScope(config));
        var mode = new WorkspaceDataModeService(settings, config, IndependentEnvironment());
        Assert.True(mode.IsLocalOnly && mode.IsIndependentInstallation);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Equal("WorkspaceSelection.LocalSelectedWorkspaceId", mode.GetSelectedWorkspaceSettingKey());
        Assert.Equal("Cloud", settings.Get("WorkspaceDataMode", ""));
        Assert.Equal("preserve", settings.Get("CloudWorkspace.KanbanSession", ""));

        var normal = new WorkspaceDataModeService(settings, new ConfigurationBuilder().Build(), IndependentEnvironment());
        Assert.False(normal.IsLocalOnly);
        Assert.True(normal.IsCloudMode);
        await normal.SetModeAsync(WorkspaceDataMode.Local);
        Assert.False(normal.IsCloudMode);
        await normal.SetModeAsync(WorkspaceDataMode.Cloud);
        Assert.True(normal.IsCloudMode);
    }

    [Fact]
    public async Task LocalOnlyModeSkipsHealthAuthenticationCallbacksAndApiRequests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["CloudWorkspace:Enabled"] = "false" }).Build();
        var mode = new WorkspaceDataModeService(new FakeSettingsService(), config, IndependentEnvironment());
        var router = new ProtocolActivationRouter(Unused<IBillingCheckoutReturnCoordinator>(),
            Unused<IExternalAuthReturnCoordinator>(), Unused<IMicrosoftTodoReturnCoordinator>(), mode);
        router.QueueActivationUri(new Uri("kanban-community://auth/callback"));
        await router.ProcessPendingAsync();
        await router.ProcessAppActivatedAsync();

        using var http = new HttpClient(new AuthHeaderHandler(Unused<IApiAccessTokenProvider>(), mode)
            { InnerHandler = new NoNetworkHandler() });
        var probe = new BackendAvailabilityService(http, config, mode, Unused<ILoggerService>());
        Assert.Equal(BackendAvailabilityState.Unavailable, (await probe.CheckAsync()).State);
        foreach (var anonymous in new[] { false, true })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/");
            request.Options.Set(new HttpRequestOptionsKey<bool>("KanbanTasker.Anonymous"), anonymous);
            await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(request));
        }
    }

    [Theory]
    [InlineData("kanbantasker", "")]
    [InlineData("kanbantasker-staging", "Staging")]
    public void RegisteredAppsRetainTheirExistingWorkspaceModeAndAttachmentPolicy(string scheme, string scope)
    {
        var settings = new FakeSettingsService();
        settings.Set("WorkspaceDataMode", "Cloud");
        var mode = new WorkspaceDataModeService(settings, new ConfigurationBuilder().Build(),
            new ClientEnvironmentOptions { ProtocolScheme = scheme, SettingsNamespace = scope });
        Assert.False(mode.IsIndependentInstallation);
        Assert.False(mode.IsLocalOnly);
        Assert.True(mode.IsCloudMode);
    }

    private static T Unused<T>() where T : class => DispatchProxy.Create<T, UnusedService>();
    public class UnusedService : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            throw new InvalidOperationException($"Local-only mode unexpectedly invoked {method?.Name}.");
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Request reached network transport.");
    }

    [Fact]
    public void Staging_ReadsAndWritesOnlyNamespacedKeys()
    {
        var inner = new FakeSettingsService();
        inner.Set("CloudWorkspace.KanbanSession", "normal-session");
        var scoped = new ScopedSettingsService(inner, CreateEnvironment("Staging"));

        scoped.Set("CloudWorkspace.KanbanSession", "staging-session");

        Assert.Equal("staging-session", scoped.Get("CloudWorkspace.KanbanSession", string.Empty));
        Assert.Equal("normal-session", inner.Get("CloudWorkspace.KanbanSession", string.Empty));
        Assert.Equal("staging-session", inner.Get("Staging::CloudWorkspace.KanbanSession", string.Empty));
    }

    [Fact]
    public void Staging_ForwardsOnlyItsOwnSettingChangesWithoutPrefix()
    {
        var inner = new FakeSettingsService();
        var scoped = new ScopedSettingsService(inner, CreateEnvironment("Staging"));
        var observed = new List<string>();
        scoped.SettingChanged += (_, key) => observed.Add(key);

        inner.Set("CloudWorkspace.Mode", "Cloud");
        inner.Set("Staging::CloudWorkspace.Mode", "Local");

        Assert.Equal(["CloudWorkspace.Mode"], observed);
    }

    [Fact]
    public void Development_PreservesLegacyKeys()
    {
        var inner = new FakeSettingsService();
        var scoped = new ScopedSettingsService(inner, CreateEnvironment(string.Empty));

        scoped.Set("CloudWorkspace.Mode", "Local");

        Assert.Equal("Local", inner.Get("CloudWorkspace.Mode", string.Empty));
    }

    private static ClientEnvironmentOptions IndependentEnvironment() => new()
    {
        ProtocolScheme = "kanban-community",
        SettingsNamespace = "Community"
    };

    private static ClientEnvironmentOptions CreateEnvironment(string settingsNamespace) => new()
    {
        SettingsNamespace = settingsNamespace
    };

    private sealed class FakeSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public event EventHandler<string>? SettingChanged;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typedValue
                ? typedValue
                : defaultValue;

        public void Set<T>(string key, T value)
        {
            _values[key] = value;
            SettingChanged?.Invoke(this, key);
        }
    }
}
