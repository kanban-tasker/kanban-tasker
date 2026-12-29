namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoChecklistItemDto
{
    public string ExternalId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsChecked { get; set; }
    public DateTimeOffset? LastModifiedAt { get; set; }
}
