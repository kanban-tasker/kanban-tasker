using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public enum WorkspaceCatalogState
{
    Available,
    SignInRequired,
    AccessRequired,
    EnvironmentAccessDenied,
    Unavailable
}

public sealed record WorkspaceCatalogLoadResult(
    WorkspaceCatalogState State,
    IReadOnlyList<WorkspaceDto> Workspaces,
    string Message = "")
{
    public bool IsAvailable => State == WorkspaceCatalogState.Available;

    // Set only by server-backed migration discovery, not inferred from a client-visible board count.
    public bool CanReuseEmptyWorkspacesForImport { get; init; }

    public static WorkspaceCatalogLoadResult Available(IReadOnlyList<WorkspaceDto> workspaces) =>
        new(WorkspaceCatalogState.Available, workspaces);

    public static WorkspaceCatalogLoadResult Failure(WorkspaceCatalogState state, string message) =>
        new(state, Array.Empty<WorkspaceDto>(), message);
}
