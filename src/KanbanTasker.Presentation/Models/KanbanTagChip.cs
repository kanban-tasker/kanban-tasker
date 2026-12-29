namespace KanbanTasker.Presentation.Models;

public sealed class KanbanTagChip
{
    public string Name { get; set; } = string.Empty;

    public string RemoveLabel => $"Remove {Name} from this task";

    public string ColorHex { get; set; } = "#E7F0FF";

    public string ToolTipText { get; set; } = string.Empty;

    public bool IsExpansionControl { get; set; }

    public System.Windows.Input.ICommand? Command { get; set; }
}
