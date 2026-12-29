namespace KanbanTasker.Shared.Models;

public sealed class PageRequest
{
    public int PageSize { get; set; } = 50;

    public string? Cursor { get; set; }
}
