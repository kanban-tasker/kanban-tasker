namespace KanbanTasker.Shared.Dto;

/// <summary>Authorized agenda board choice, not a complete editable board.</summary>
public sealed record AgendaBoardSummaryDto(
    int Id,
    int WorkspaceId,
    string WorkspaceName,
    string Name,
    string NotesPreview,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ArchivedAt,
    int TaskCount)
{
    public string? DisplayLabel { get; init; }
}
