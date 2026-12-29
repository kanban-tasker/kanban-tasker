namespace KanbanTasker.Presentation.Models;

public sealed record BoardNavigationRequest(
    int? WorkspaceId,
    int BoardId,
    int? TaskId = null,
    bool NotifyWhenTargetUnavailable = false);
