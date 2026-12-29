using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KanbanTasker.Api.Mcp.BrowserUi;

internal sealed partial class McpBrowserUiBundle
{
    internal const int MaximumManifestBytes = 128 * 1024;
    internal const int MaximumBuildInfoBytes = 64 * 1024;
    internal const int MaximumFileBytes = 8 * 1024 * 1024;
    internal const int MaximumTotalBytes = 32 * 1024 * 1024;
    private static readonly string[] RequiredPaths = ["/index.html", "/msal-popup.html", "/favicon.png", "/kanban-tasker-logo.png", "/push-sw.js"];
    private readonly Dictionary<string, byte[]> files;

    private McpBrowserUiBundle(string revision, Dictionary<string, byte[]> files)
    {
        Revision = revision;
        this.files = files;
    }

    public string Revision { get; }
    public IEnumerable<string> PublicPaths => files.Keys.Where(path => path != "/index.html");
    public ReadOnlyMemory<byte> Read(string path) => files[path];

    public static McpBrowserUiBundle Load(string root, string expectedManifestHash)
    {
        Require(IsHash(expectedManifestHash));
        var manifestBytes = ReadFile(root, "/manifest.json", MaximumManifestBytes);
        Require(Hash(manifestBytes).Equals(expectedManifestHash, StringComparison.OrdinalIgnoreCase));
        using var document = JsonDocument.Parse(manifestBytes, new() { MaxDepth = 8 });
        var manifest = document.RootElement;
        Object(manifest, "schemaVersion", "frontendRevision", "sourceImageId", "buildInfoSha256", "files");
        Require(manifest.GetProperty("schemaVersion").GetInt32() == 1);
        var revision = Text(manifest, "frontendRevision");
        Require(IsLowerHex(revision, 40));
        var image = Text(manifest, "sourceImageId");
        Require(image.StartsWith("sha256:", StringComparison.Ordinal) && IsLowerHex(image[7..], 64));
        var files = LoadFiles(root, manifest.GetProperty("files"));
        foreach (var path in RequiredPaths) Require(files.ContainsKey(path));
        var buildInfo = ReadFile(root, "/build-info.json", MaximumBuildInfoBytes);
        Require(Hash(buildInfo) == Text(manifest, "buildInfoSha256"));
        ValidateBuildInfo(buildInfo, revision, files);
        ValidateInventory(root, files.Keys);
        return new McpBrowserUiBundle(revision, files);
    }

    private static Dictionary<string, byte[]> LoadFiles(string root, JsonElement entries)
    {
        Require(entries.ValueKind == JsonValueKind.Array && entries.GetArrayLength() is >= 5 and <= 256);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var insensitivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in entries.EnumerateArray())
        {
            Object(entry, "path", "length", "sha256");
            var path = Text(entry, "path");
            var length = entry.GetProperty("length").GetInt64();
            var hash = Text(entry, "sha256");
            Require(IsPublicPath(path) && insensitivePaths.Add(path) && IsLowerHex(hash, 64));
            Require(length is > 0 and <= MaximumFileBytes && (total += length) <= MaximumTotalBytes);
            var bytes = ReadFile(root, path, MaximumFileBytes);
            Require(bytes.LongLength == length && Hash(bytes) == hash);
            files.Add(path, bytes);
        }
        return files;
    }

    private static void ValidateBuildInfo(byte[] bytes, string revision, Dictionary<string, byte[]> files)
    {
        using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 8 });
        var info = document.RootElement;
        Object(info, "schemaVersion", "version", "revision", "indexSha256", "popupSha256", "assets");
        Require(info.GetProperty("schemaVersion").GetInt32() == 1 && Text(info, "revision") == revision);
        Require(Text(info, "version") is { Length: > 0 and <= 128 });
        Require(Text(info, "indexSha256") == Hash(files["/index.html"]) && Text(info, "popupSha256") == Hash(files["/msal-popup.html"]));
        var assets = info.GetProperty("assets");
        Require(assets.ValueKind == JsonValueKind.Array && assets.GetArrayLength() is > 0 and <= 16);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets.EnumerateArray())
        {
            Object(asset, "path", "sha256");
            var path = Text(asset, "path");
            Require(path.StartsWith("/assets/", StringComparison.Ordinal) && seen.Add(path) && files.ContainsKey(path));
            Require(Text(asset, "sha256") == Hash(files[path]));
        }
    }

    private static void ValidateInventory(string root, IEnumerable<string> paths)
    {
        var expected = paths.Append("/manifest.json").Append("/build-info.json").ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var info = new FileInfo(entry);
            Require((info.Attributes & FileAttributes.ReparsePoint) == 0 && info.LinkTarget is null);
            if ((info.Attributes & FileAttributes.Directory) != 0)
            {
                Require(Path.GetFileName(entry) == "assets");
                foreach (var asset in Directory.EnumerateFileSystemEntries(entry))
                    Require(expected.Remove("/assets/" + Path.GetFileName(asset)));
            }
            else Require(expected.Remove("/" + Path.GetFileName(entry)));
        }
        Require(expected.Count == 0);
    }

    private static byte[] ReadFile(string root, string path, int maximum)
    {
        Require(Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0);
        if (path.StartsWith("/assets/", StringComparison.Ordinal))
            Require((File.GetAttributes(Path.Combine(root, "assets")) & FileAttributes.ReparsePoint) == 0);
        var file = new FileInfo(Path.Combine(root, path[1..].Replace('/', Path.DirectorySeparatorChar)));
        Require((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && file.LinkTarget is null);
        Require(file.Length is > 0 && file.Length <= maximum);
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(McpBrowserUiFileGuard.IsRegularSingleLink(stream.SafeFileHandle, file.Length));
        var bytes = new byte[(int)file.Length];
        stream.ReadExactly(bytes);
        Require(stream.ReadByte() == -1);
        return bytes;
    }

    internal static bool IsPublicPath(string path) => !path.Equals("/assets/kanban-tasker-logo.png", StringComparison.OrdinalIgnoreCase) &&
        (RequiredPaths.Contains(path, StringComparer.Ordinal) || Path.GetFileName(path).Length <= 160 && AssetPath().IsMatch(path));
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool IsLowerHex(string value, int length) => value.Length == length && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString() ?? throw new InvalidDataException("mcp_browser_ui_bundle_invalid");
    private static void Require(bool condition) { if (!condition) throw new InvalidDataException("mcp_browser_ui_bundle_invalid"); }

    private static void Object(JsonElement value, params string[] names)
    {
        Require(value.ValueKind == JsonValueKind.Object);
        var remaining = names.ToHashSet(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject()) Require(remaining.Remove(property.Name));
        Require(remaining.Count == 0);
    }

    [GeneratedRegex(@"\A/assets/[A-Za-z0-9][A-Za-z0-9_.-]{0,159}\.(?:js|css|png|jpg|jpeg|gif|svg|webp|avif|ico|woff|woff2|ttf|otf)\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetPath();
}
