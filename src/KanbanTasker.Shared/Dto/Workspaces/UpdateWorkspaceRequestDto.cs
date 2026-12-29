namespace KanbanTasker.Shared.Dto;

public sealed class UpdateWorkspaceRequestDto
{
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }
}
