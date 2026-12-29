namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoSyncSummaryDto
{
    public string AccountName { get; set; } = string.Empty;
    public DateTimeOffset? LastRefreshAt { get; set; }
    public int CachedTaskCount { get; set; }
}
