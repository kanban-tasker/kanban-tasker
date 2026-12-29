using KanbanTasker.Shared.Services;
using System;

namespace KanbanTasker.WinUI.Services;

public sealed class WorkspaceTagCatalogChangedNotifier : IWorkspaceTagCatalogChangedNotifier
{
    public event EventHandler<int>? CatalogChanged;

    public void NotifyChanged(int workspaceId) => CatalogChanged?.Invoke(this, workspaceId);
}
