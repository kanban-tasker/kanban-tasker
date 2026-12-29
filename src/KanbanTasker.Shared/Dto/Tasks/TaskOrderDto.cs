namespace KanbanTasker.Shared.Dto;

public sealed class TaskOrderDto
{
    public int Id { get; set; }
    public string Category { get; set; } = string.Empty;
    public long PositionKey { get; set; }
}
