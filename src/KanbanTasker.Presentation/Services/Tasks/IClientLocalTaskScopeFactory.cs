using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Freezes local persistence ownership before task work is queued.</summary>
public interface IClientLocalTaskScopeFactory
{
    ITaskServices CaptureLocalWorkspace(int workspaceId);
}

public interface IClientLocalBoardScopeFactory
{
    IBoardServices CaptureLocalWorkspace(int workspaceId);
}

public interface IClientLocalBoardReadScopeFactory
{
    IBoardReadService CaptureLocalWorkspace(int workspaceId);
}

public static class LocalTaskScope
{
    public static ITaskServices Capture(ITaskServices services, int? workspaceId) =>
        services is IClientLocalTaskScopeFactory factory
            ? factory.CaptureLocalWorkspace(RequireWorkspace(workspaceId))
            : services;

    public static IBoardServices CaptureBoards(IBoardServices services, int? workspaceId) =>
        services is IClientLocalBoardScopeFactory factory
            ? factory.CaptureLocalWorkspace(RequireWorkspace(workspaceId))
            : services;

    private static int RequireWorkspace(int? workspaceId) => workspaceId is > 0
        ? workspaceId.Value
        : throw new OperationCanceledException("Select a local workspace before editing tasks.");
}
