namespace KanbanTasker.Shared.Dto;

public sealed class TaskActivityEntryDto
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public int? AuthorUserProfileId { get; set; }
    public string AuthorDisplayName { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class CreateTaskActivityEntryRequestDto
{
    public string Body { get; set; } = string.Empty;
}

public sealed class UpdateTaskActivityEntryRequestDto
{
    public string Body { get; set; } = string.Empty;
}
