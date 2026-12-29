namespace KanbanTasker.Shared.Models;

public sealed class AiWorkspaceContextQuery
{
    /// <summary>
    /// Client projection semantics: web-v1, android-v1, winui-v1 or ios-v1.
    /// iOS preserves raw due ordering with manual task ties and selected-task activity ties.
    /// </summary>
    public string Profile { get; set; } = "";
    public int? BoardId { get; set; }
    public string? TimeZoneId { get; set; }
}
