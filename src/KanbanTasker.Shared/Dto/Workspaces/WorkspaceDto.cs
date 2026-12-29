namespace KanbanTasker.Shared.Dto;

public sealed class WorkspaceDto
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public string Role { get; set; } = "Owner";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public int BoardCount { get; set; }

    public int ListCount { get; set; }
}
