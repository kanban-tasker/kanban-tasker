using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Freezes local tag ownership before metadata work is queued.</summary>
public interface IClientLocalTagScopeFactory
{
    ITagServices CaptureLocalWorkspace(int workspaceId);
}

public static class LocalTagScope
{
    public static ITagServices Capture(ITagServices tags, int? workspaceId) => tags is IClientLocalTagScopeFactory factory
        ? factory.CaptureLocalWorkspace(workspaceId is > 0 ? workspaceId.Value
            : throw new OperationCanceledException("Select a local workspace before loading tags."))
        : tags;
}
