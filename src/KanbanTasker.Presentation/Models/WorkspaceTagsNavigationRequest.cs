using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Presentation.Models;

public sealed record WorkspaceTagsNavigationRequest(
    int WorkspaceId,
    string WorkspaceName,
    NavigationPageKeys ReturnPage);
