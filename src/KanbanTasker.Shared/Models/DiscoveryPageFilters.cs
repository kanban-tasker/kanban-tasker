namespace KanbanTasker.Shared.Models;

public sealed class DiscoveryPageFilters
{
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Query { get; set; } = string.Empty;

    /// <summary>active, archived or all; null preserves the includeArchived compatibility parameter.</summary>
    public string? Archive { get; set; }
}
