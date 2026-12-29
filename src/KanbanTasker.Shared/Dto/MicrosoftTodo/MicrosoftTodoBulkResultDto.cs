namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoBulkResultDto
{
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public List<string> Messages { get; set; } = [];
}
