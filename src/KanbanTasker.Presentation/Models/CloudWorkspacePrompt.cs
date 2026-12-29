namespace KanbanTasker.Presentation.Models;

public enum CloudWorkspacePromptKind
{
    MoveLocalWorkspace,
    UseExistingCloud
}

public sealed record CloudWorkspacePrompt(int UserId, long Generation, CloudWorkspacePromptKind Kind);
