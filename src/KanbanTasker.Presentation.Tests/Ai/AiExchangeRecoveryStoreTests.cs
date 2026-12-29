using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AiExchangeRecoveryStoreTests
{
    [Fact]
    public void RestartPreservesIdentityAndCooldownButIsolatesAccountWorkspaceAndEnvironment()
    {
        var settings = new Settings();
        var entry = Entry(1);
        new AiExchangeRecoveryStore(settings, "https://dev.example/").Save(entry);
        var restarted = new AiExchangeRecoveryStore(settings, "https://dev.example");
        Assert.Equal(entry, restarted.Find(7, 3, 1));
        Assert.Null(restarted.Find(8, 3, 1));
        Assert.Null(restarted.Find(7, 4, 1));
        Assert.Null(new AiExchangeRecoveryStore(settings, "https://production.example").Find(7, 3, 1));
        Assert.DoesNotContain("Content", Assert.Single(settings.Values).Value);
    }

    [Fact]
    public void LateCompletionCannotRemoveReplacementIdentity()
    {
        var store = new AiExchangeRecoveryStore(null, "dev");
        var original = Entry(1);
        var replacement = original with { ClientMessageId = "replacement" };
        store.Save(original);
        store.Save(replacement);
        store.Remove(original);
        Assert.Equal(replacement, store.Find(7, 3, 1));
    }

    [Fact]
    public void RegistryIsBoundedAndExpiredEntriesDoNotConsumeCapacity()
    {
        var store = new AiExchangeRecoveryStore(null, "dev");
        store.Save(Entry(99) with { CreatedAt = DateTimeOffset.UtcNow.AddDays(-31) });
        for (var id = 1; id <= 32; id++) store.Save(Entry(id));
        Assert.Throws<InvalidOperationException>(() => store.Save(Entry(33)));
        Assert.Null(store.Find(7, 3, 99));
    }

    internal static AiExchangeRecoveryEntry Entry(long id) => new(7, 3, id, "original-request",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(30));

    internal sealed class Settings : ISettingsService
    {
        public Dictionary<string, string> Values { get; } = [];
        public event EventHandler<string>? SettingChanged { add { } remove { } }
        public T Get<T>(string key, T defaultValue) => Values.TryGetValue(key, out var value) ? (T)(object)value : defaultValue;
        public void Set<T>(string key, T value) => Values[key] = (string)(object)value!;
    }
}
