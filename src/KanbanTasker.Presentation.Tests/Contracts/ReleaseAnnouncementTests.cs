using System.Xml.Linq;
using KanbanTasker.Services.LaunchExperience;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ReleaseAnnouncementTests
{
    private static Stream Resource(string name) =>
        typeof(ReleaseAnnouncementTests).Assembly.GetManifestResourceStream($"WinUi.{name}")
        ?? throw new InvalidDataException(name);

    private static Version InstalledVersion()
    {
        using var manifest = Resource("PackageManifest");
        return Version.Parse(XDocument.Load(manifest).Root!.Elements()
            .Single(e => e.Name.LocalName == "Identity").Attribute("Version")!.Value);
    }

    [Fact]
    public async Task UpgradeShowsCurrentReleaseOnceAndKeepsHistoryAvailableInSettings()
    {
        var installed = InstalledVersion();
        using var notes = Resource("ReleaseNotes");
        var catalog = ReleaseNotesCatalog.Load(notes);
        var current = Assert.IsType<ReleaseNotesDisplay>(catalog.ForDisplay(installed, includeHistory: false));
        Assert.Empty(current.Previous);
        var history = Assert.IsType<ReleaseNotesDisplay>(catalog.ForDisplay(installed, includeHistory: true));
        Assert.NotEmpty(history.Previous);
        var settings = new Settings();
        var launch = new ReleaseNotesExperienceService(settings);
        launch.InitializeLaunch(history.Previous[0].Version, isFreshInstallation: true);
        launch.InitializeLaunch(installed, isFreshInstallation: false);

        static Task<bool> Accept(CancellationToken token) => Task.FromResult(true);
        Assert.True(await launch.ShowAsync(current.Current, true, Accept));
        var next = new ReleaseNotesExperienceService(settings);
        Assert.False(await next.ShowAsync(current.Current, true, Accept));
        Assert.True(await next.ShowAsync(history.Current, false, Accept));
        var fresh = new ReleaseNotesExperienceService(new Settings());
        fresh.InitializeLaunch(installed, isFreshInstallation: true);
        Assert.False(await fresh.ShowAsync(current.Current, true, Accept));
    }

    [Fact]
    public void SettingsAndAnnouncementLinkToTheWindowsRepository()
    {
        const string repository = "https://github.com/kanban-tasker/kanban-tasker";
        using var page = Resource("Settings.Xaml");
        var link = Assert.Single(XDocument.Load(page).Descendants(), e =>
            e.Name.LocalName == "HyperlinkButton" && e.Attribute("NavigateUri")?.Value == repository);
        Assert.DoesNotContain(link.AncestorsAndSelf(), e => e.Attribute("Visibility") is not null);
        using var notes = Resource("ReleaseNotes");
        var installed = InstalledVersion();
        var packagingRevision = new Version(installed.Major, installed.Minor, installed.Build, 123);
        var history = Assert.IsType<ReleaseNotesDisplay>(ReleaseNotesCatalog.Load(notes)
            .ForDisplay(packagingRevision, includeHistory: true));
        var announcement = Assert.Single(history.Previous.Prepend(history.Current),
            entry => entry.Summary == "Kanban Tasker is now open source.");
        Assert.Contains(announcement.Sections, section => section.Link == new Uri(repository));
    }

    private sealed class Settings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = [];
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
        public void Set<T>(string key, T value)
        {
            _values[key] = value;
            SettingChanged?.Invoke(this, key);
        }
    }
}
