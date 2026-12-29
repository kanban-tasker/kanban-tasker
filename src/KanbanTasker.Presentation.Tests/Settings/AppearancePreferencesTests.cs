using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AppearancePreferencesTests
{
    [Fact]
    public void NewInstallationFollowsSystemWithoutWritingSettings()
    {
        var storage = new Settings();
        Assert.Equal(AppAppearance.System, new AppearancePreferences(storage).Read());
        Assert.Empty(storage.Values);
    }

    [Theory]
    [InlineData(AppAppearance.Light)]
    [InlineData(AppAppearance.Dark)]
    public void ChoiceSurvivesRecreationAndCanReturnToSystem(AppAppearance appearance)
    {
        var storage = new Settings();
        storage.Set("DefaultView", "Boards");
        var notifications = new List<string>();
        storage.SettingChanged += (_, key) => notifications.Add(key);
        new AppearancePreferences(storage).Write(appearance);

        var reopened = new AppearancePreferences(storage);
        Assert.Equal(appearance, reopened.Read());
        reopened.Write(appearance);
        Assert.Single(notifications);
        reopened.Write(AppAppearance.System);
        Assert.Equal(AppAppearance.System, new AppearancePreferences(storage).Read());
        Assert.Equal(new[] { AppearancePreferences.SettingKey, AppearancePreferences.SettingKey }, notifications);
        Assert.Equal("Boards", storage.Get("DefaultView", "Home"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("99")]
    public void UnrecognizedStoredPreferenceFallsBackToSystem(string stored)
    {
        var storage = new Settings();
        storage.Set(AppearancePreferences.SettingKey, stored);
        var preferences = new AppearancePreferences(storage);
        Assert.Equal(AppAppearance.System, preferences.Read());
        preferences.Write(AppAppearance.Dark);
        Assert.Equal(AppAppearance.Dark, preferences.Read());
    }

    [Fact]
    public void InvalidSelectionDoesNotOverwriteSavedChoice()
    {
        var preferences = new AppearancePreferences(new Settings());
        preferences.Write(AppAppearance.Light);
        Assert.Throws<ArgumentOutOfRangeException>(() => preferences.Write((AppAppearance)99));
        Assert.Equal(AppAppearance.Light, preferences.Read());
    }

    private sealed class Settings : ISettingsService
    {
        public Dictionary<string, object?> Values { get; } = [];
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T fallback) => Values.TryGetValue(key, out var value) && value is T typed ? typed : fallback;
        public void Set<T>(string key, T value) { Values[key] = value; SettingChanged?.Invoke(this, key); }
    }
}
