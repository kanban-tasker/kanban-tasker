namespace KanbanTasker.Shared.Dto;

/// <summary>Coarse client reports for directory analytics. Never authorize an operation from these values.</summary>
public static class AccountPlatforms
{
    public const string Unknown = "unknown";
    public const string Windows = "windows";
    public const string Android = "android";
    public const string Web = "web";
    public const string Ios = "ios";
    public const string Macos = "macos";
    public const string Apple = "apple";
    public const string Mcp = "mcp";

    public static IReadOnlyList<string> All { get; } =
        Array.AsReadOnly(new[] { Windows, Web, Android, Ios, Macos, Apple, Mcp, Unknown });
}
