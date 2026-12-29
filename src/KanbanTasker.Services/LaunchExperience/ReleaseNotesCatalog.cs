using System.Text.Json;

namespace KanbanTasker.Services.LaunchExperience;

public sealed record ReleaseNoteSection(string Heading, IReadOnlyList<string> Changes,
    Uri? Link = null, string? LinkLabel = null)
{
    public bool HasLink => Link is not null;
}

public sealed record AppReleaseNotes(Version Version, string Summary, IReadOnlyList<ReleaseNoteSection> Sections)
{
    public string VersionLabel => $"Version {Version.Major}.{Version.Minor}.{Version.Build}";
}

public sealed record ReleaseNotesDisplay(AppReleaseNotes Current, IReadOnlyList<AppReleaseNotes> Previous);

public sealed class ReleaseNotesCatalog
{
    private readonly IReadOnlyList<AppReleaseNotes> _releases;

    private ReleaseNotesCatalog(IReadOnlyList<AppReleaseNotes> releases) => _releases = releases;

    // Store packaging revisions can change without changing the release's notes.
    public AppReleaseNotes? FindForInstalledVersion(Version installedVersion) => _releases.SingleOrDefault(release =>
        release.Version.Major == installedVersion.Major && release.Version.Minor == installedVersion.Minor
        && release.Version.Build == installedVersion.Build);

    public ReleaseNotesDisplay? ForDisplay(Version installedVersion, bool includeHistory)
    {
        var current = FindForInstalledVersion(installedVersion);
        if (current is null) return null;

        var previous = includeHistory
            ? _releases.Where(release => release.Version < current.Version).OrderByDescending(release => release.Version).ToArray()
            : Array.Empty<AppReleaseNotes>();
        return new ReleaseNotesDisplay(current, previous);
    }

    public static ReleaseNotesCatalog Load(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        var releases = document.RootElement.GetProperty("releases").EnumerateArray().Select(ReadRelease).ToArray();
        if (releases.Length == 0 || releases.Select(release => release.Version).Distinct().Count() != releases.Length)
            throw new InvalidDataException("Bundled release notes must have unique release versions.");
        return new ReleaseNotesCatalog(releases);
    }

    private static AppReleaseNotes ReadRelease(JsonElement element)
    {
        if (!Version.TryParse(element.GetProperty("version").GetString(), out var version) || version.Build < 0
            || version.Revision > 0)
            throw new InvalidDataException("Release notes require a major.minor.build version without a packaging revision.");
        var sections = element.GetProperty("sections").EnumerateArray().Select(ReadSection).ToArray();
        if (sections.Length == 0 || sections.Any(section => section.Changes.Count == 0))
            throw new InvalidDataException("Release notes require nonempty sections.");
        return new AppReleaseNotes(new Version(version.Major, version.Minor, version.Build, 0),
            ReadText(element.GetProperty("summary")), sections);
    }

    private static ReleaseNoteSection ReadSection(JsonElement section)
    {
        Uri? link = null;
        string? label = null;
        if (section.TryGetProperty("link", out var target))
        {
            if (!Uri.TryCreate(target.GetString(), UriKind.Absolute, out link) || link.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Release note links must use absolute HTTPS addresses.");
            label = ReadText(section.GetProperty("linkLabel"));
        }
        return new ReleaseNoteSection(ReadText(section.GetProperty("heading")),
            section.GetProperty("changes").EnumerateArray().Select(ReadText).ToArray(), link, label);
    }

    private static string ReadText(JsonElement element) => !string.IsNullOrWhiteSpace(element.GetString())
        ? element.GetString()!.Trim() : throw new InvalidDataException("Release note text cannot be empty.");
}
