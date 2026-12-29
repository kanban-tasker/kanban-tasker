namespace KanbanTasker.Shared.Dto;

public sealed class TaskListDto
{
    public int Id { get; set; }
    public int? WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#0C66E4";
    public string IconKey { get; set; } = "List";
    public int SortOrder { get; set; }
    /// <summary>Create-only request option. The server appends after its complete workspace list order.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AppendToEnd { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public ICollection<TaskListItemDto> Items { get; set; } = [];
}
