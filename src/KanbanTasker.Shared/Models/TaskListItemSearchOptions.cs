namespace KanbanTasker.Shared.Models;

public sealed class TaskListItemSearchOptions
{
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Query { get; set; } = string.Empty;
    public bool IncludeCompleted { get; set; }
    public bool IncludeArchived { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
    public DateTimeOffset? DueTodayFrom { get; set; }
    public DateTimeOffset? DueTodayTo { get; set; }
    public TaskListItemPageOrder Order { get; set; }
    public TaskListItemSearchScope SearchScope { get; set; }
    // Omit additive defaults from protected cursor bindings used by older clients.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TaskListItemCompletion? Completion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public TaskListItemDuePresence DuePresence { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ExclusiveBefore { get; set; }
}

public enum TaskListItemPageOrder
{
    Manual,
    Due
}

public enum TaskListItemSearchScope
{
    All,
    TitleAndTags,
    TitleAndNotes
}

public enum TaskListItemCompletion
{
    Open,
    Completed,
    All
}

public enum TaskListItemDuePresence
{
    Any,
    Dated,
    Undated
}
