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
