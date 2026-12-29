namespace KanbanTasker.Presentation.Models;

public sealed class AgendaColumnOption
{
    public AgendaColumnOption(string name)
    {
        Name = name ?? string.Empty;
    }

    public string Name { get; }
}
