namespace KanbanTasker.Presentation.Models;

/// <summary>Consent and draft ownership captured before opening a Lists modal.</summary>
public sealed record ListInteractionContext(
    Guid ViewId,
    int? WorkspaceId,
    int? AccountId,
    long AuthenticationGeneration,
    bool Cloud,
    long SelectionGeneration,
    long EditorGeneration,
    int? ListId,
    string EditorMode,
    int? EditorListId,
    int? EditorItemId);

public sealed record ListItemSelection(KanbanTasker.Shared.Dto.TaskListItemDto Item, ListInteractionContext Context);
