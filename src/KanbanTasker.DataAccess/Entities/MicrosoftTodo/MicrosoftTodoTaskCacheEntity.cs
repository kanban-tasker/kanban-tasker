namespace KanbanTasker.DataAccess.Entities;

public sealed class MicrosoftTodoTaskCacheEntity
{
    public int Id { get; set; }
    public int? UserProfileId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string ExternalListId { get; set; } = string.Empty;
    public string ExternalListName { get; set; } = string.Empty;
    public string ExternalTaskId { get; set; } = string.Empty;
    public string ETag { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Importance { get; set; } = "normal";
    public string Status { get; set; } = "notStarted";
    public string Categories { get; set; } = string.Empty;
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? LastModifiedAt { get; set; }
    public DateTimeOffset? StartAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }
    public bool IsReminderOn { get; set; }
    public int ChecklistCount { get; set; }
    public int CompletedChecklistCount { get; set; }
    public DateTimeOffset LastRefreshedAt { get; set; } = DateTimeOffset.Now;
}
