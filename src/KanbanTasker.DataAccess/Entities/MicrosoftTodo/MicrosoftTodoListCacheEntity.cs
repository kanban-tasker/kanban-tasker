namespace KanbanTasker.DataAccess.Entities;

public sealed class MicrosoftTodoListCacheEntity
{
    public int Id { get; set; }
    public int? UserProfileId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string ExternalListId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsSelected { get; set; } = true;
    public DateTimeOffset LastRefreshedAt { get; set; } = DateTimeOffset.Now;
}
