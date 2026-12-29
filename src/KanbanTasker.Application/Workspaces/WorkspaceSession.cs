namespace KanbanTasker.Application.Workspaces;

public sealed record WorkspaceSession(int UserProfileId, int WorkspaceId, string WorkspaceName);
