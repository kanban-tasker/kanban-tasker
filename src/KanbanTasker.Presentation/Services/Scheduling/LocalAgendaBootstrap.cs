using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public static class LocalAgendaBootstrap
{
    public static async Task InitializeAsync(IWorkspaceSelectionService? workspace, Func<bool> isCurrent)
    {
        Verify();
        if (workspace is { IsLoaded: false })
        {
            await workspace.InitializeAsync();
            Verify();
            if (!workspace.IsLoaded)
                throw new InvalidOperationException("Local workspaces could not be loaded. Retry after workspace initialization completes.");
        }

        void Verify()
        {
            if (!isCurrent()) throw new OperationCanceledException("The local agenda owner changed.");
        }
    }
}
