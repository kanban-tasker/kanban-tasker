namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoBulkImportRequestDto
{
    public IReadOnlyList<MicrosoftTodoTaskReferenceDto> Tasks { get; set; } = [];
    public MicrosoftTodoAddOptions Options { get; set; } = new();
}
