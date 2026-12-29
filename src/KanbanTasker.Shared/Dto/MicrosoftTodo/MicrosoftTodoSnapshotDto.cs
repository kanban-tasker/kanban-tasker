namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoSnapshotDto
{
    public string AccountName { get; set; } = string.Empty;
    public IReadOnlyList<MicrosoftTodoListCacheDto> Lists { get; set; } = [];
    public IReadOnlyList<MicrosoftTodoTaskCacheDto> Tasks { get; set; } = [];
    public MicrosoftTodoSyncSummaryDto Summary { get; set; } = new();
}
