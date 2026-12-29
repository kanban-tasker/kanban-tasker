using System;

namespace KanbanTasker.Presentation.Services;

public interface ILocalWorkspaceDataRefreshNotifier
{
    event EventHandler? LocalWorkspaceDataChanged;

    void NotifyLocalWorkspaceDataChanged();
}

public sealed class LocalWorkspaceDataRefreshNotifier : ILocalWorkspaceDataRefreshNotifier
{
    public event EventHandler? LocalWorkspaceDataChanged;

    public void NotifyLocalWorkspaceDataChanged()
    {
        LocalWorkspaceDataChanged?.Invoke(this, EventArgs.Empty);
    }
}
