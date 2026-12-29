using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class DescriptionPreviewPreferencesTests
{
    [Fact]
    public void PreferencesSurviveServiceRecreationAndRemainIndependent()
    {
        var storage = new Settings();
        var preferences = new DescriptionPreviewPreferences(storage);
        Assert.Equal(2, preferences.Read(DescriptionPreviewScope.Board));
        Assert.Equal(4, preferences.Read(DescriptionPreviewScope.Agenda));
        string? changed = null;
        storage.SettingChanged += (_, key) => changed = key;
        preferences.Write(DescriptionPreviewScope.Board, 10);
        Assert.Equal("DescriptionPreview.Board", changed);
        var reopened = new DescriptionPreviewPreferences(storage);
        Assert.Equal(10, reopened.Read(DescriptionPreviewScope.Board));
        Assert.Equal(4, reopened.Read(DescriptionPreviewScope.Agenda));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(11, 10)]
    [InlineData(3.9, 3)]
    [InlineData(double.NaN, 4)]
    [InlineData(double.PositiveInfinity, 4)]
    public void InvalidInputIsBoundedWithoutLosingTheCurrentSetting(double value, int expected)
    {
        var preferences = new DescriptionPreviewPreferences(new Settings());
        preferences.Write(DescriptionPreviewScope.Agenda, value);
        Assert.Equal(expected, preferences.Read(DescriptionPreviewScope.Agenda));
    }

    private sealed class Settings : ISettingsService
    {
        private readonly Dictionary<string, object?> values = [];
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T fallback) => values.TryGetValue(key, out var value) && value is T typed ? typed : fallback;
        public void Set<T>(string key, T value) { values[key] = value; SettingChanged?.Invoke(this, key); }
    }
}
