using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Captures a local-only workspace adapter before background work is queued.</summary>
public interface IClientLocalListScopeFactory
{
    IListServices CaptureLocalWorkspace(int workspaceId);
}
