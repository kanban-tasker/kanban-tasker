namespace KanbanTasker.Presentation.Services;

/// <summary>The user must narrow context before dispatch; silently dropping context changes the request.</summary>
public sealed class AiWorkspaceContextScopeException(bool selectedBoard = false) : InvalidOperationException(
    selectedBoard
        ? "This board exceeds Kora's context limit. Choose a smaller board for this request."
        : "This workspace is too large for one Kora context. Select a specific board and try again.");
