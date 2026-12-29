namespace KanbanTasker.Shared.Models;

public sealed class AiActionPageFilters
{
    public string Status { get; set; } = "recoverable";
    public bool AutoAppliedOnly { get; set; } = true;
    public long? AnchorActionId { get; set; }
    public long? BeforeActionId { get; set; }
}
