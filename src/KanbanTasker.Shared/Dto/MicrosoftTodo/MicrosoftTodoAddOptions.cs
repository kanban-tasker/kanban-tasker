namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoAddOptions
{
    public int WorkspaceId { get; set; }
    public int BoardId { get; set; }
    public string ColumnName { get; set; } = string.Empty;
    public string Priority { get; set; } = "None";
    public bool MapImportantToHigh { get; set; } = true;
    public bool PreserveDates { get; set; } = true;
}
